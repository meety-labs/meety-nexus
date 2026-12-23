import { ApiError, waitAfter, type Api, type Attachment, type AttachmentLimits } from '../protocol';
import type { Thumbnailer } from './platform';
import { UploadQueue } from './uploads';
import { pause } from './work';

/** A file chosen for the next message: uploading, uploaded, or refused. */
export interface DraftFile {
  /** Chosen here; stays the same. */
  key: string;
  name: string;
  size: number;
  /** From 0 to 1 while it is uploading. */
  progress: number;
  /** On the server, once it is uploaded. */
  uploaded: Attachment | null;
  /** The problem type of a refusal: it waits to be tried again or removed. */
  refused: string | null;
  /** Another attempt may succeed: not for what was refused here already. */
  retryable: boolean;
  /** A small picture of a picture, made here before it is sent. */
  preview: string | null;
}

/** Refused here already: the server would refuse it, too. */
export const fileTooLarge = 'urn:meety-nexus:file-too-large';
export const tooManyFiles = 'urn:meety-nexus:too-many-attachments';

/** Refusals for being busy are tried again by themselves, this often: the server has kept nothing. */
const busyTries = 3;

/**
 * The files of the next message in one conversation: uploaded as soon as they are chosen, a few at a time through the
 * shared queue, so that sending only names them. A refused file stays until it is tried again or left out: a message is
 * never sent without some of the chosen files unless the user says so. What is taken back goes from the server, too;
 * what is never sent the server removes by itself.
 */
export class DraftFiles {
  readonly #api: Api;
  readonly #id: string;
  readonly #changed: () => void;
  readonly #thumbnail: Thumbnailer;
  readonly #queue: UploadQueue;
  readonly #random: () => number;
  readonly #uploads = new Map<string, AbortController>();
  /** The chosen files, to try them again. */
  readonly #chosen = new Map<string, File>();
  #files: readonly DraftFile[] = [];

  constructor(
    api: Api,
    id: string,
    changed: () => void,
    {
      thumbnail = () => Promise.resolve(null),
      queue = new UploadQueue(),
      random = Math.random,
    }: { thumbnail?: Thumbnailer | undefined; queue?: UploadQueue; random?: () => number } = {},
  ) {
    this.#api = api;
    this.#id = id;
    this.#changed = changed;
    this.#thumbnail = thumbnail;
    this.#queue = queue;
    this.#random = random;
  }

  get files() {
    return this.#files;
  }

  /** Sending waits for these. */
  get uploading() {
    return this.#files.some((file) => file.uploaded === null && file.refused === null);
  }

  /** Sending waits until these are tried again or left out. */
  get failed() {
    return this.#files.some((file) => file.refused !== null);
  }

  /** Uploads each file that the limits allow; the others are shown refused. */
  add(files: readonly File[], limits: AttachmentLimits) {
    let room = limits.maxPerMessage - this.#files.filter((file) => file.refused === null).length;
    const added = files.map((file): [DraftFile, File] => {
      const refused =
        room <= 0 ? tooManyFiles : file.size > limits.maxFileBytes ? fileTooLarge : null;
      if (refused === null) room--;
      const draft = {
        key: crypto.randomUUID(),
        name: file.name,
        size: file.size,
        progress: 0,
        uploaded: null,
        refused,
        retryable: false,
        preview: null,
      };
      return [draft, file];
    });
    this.#set([...this.#files, ...added.map(([draft]) => draft)]);
    for (const [draft, file] of added) {
      if (draft.refused === null) {
        this.#chosen.set(draft.key, file);
        void this.#upload(draft.key, file);
      }
      void this.#thumbnail(file).then(
        (preview) => preview && this.#change(draft.key, { preview }),
        () => undefined,
      );
    }
  }

  /** Tries the refused files again that may succeed now. */
  retry() {
    for (const file of this.#files) {
      const chosen = this.#chosen.get(file.key);
      if (file.refused === null || !file.retryable || !chosen) continue;
      this.#change(file.key, { refused: null, retryable: false, progress: 0 });
      void this.#upload(file.key, chosen);
    }
  }

  /** The message goes without the refused files. */
  leaveOutFailed() {
    for (const file of this.#files) if (file.refused !== null) this.remove(file.key);
  }

  /** Takes a file back: stops its upload, also a waiting one, or removes it from the server. */
  remove(key: string) {
    const file = this.#files.find((it) => it.key === key);
    if (!file) return;
    this.#uploads.get(key)?.abort();
    this.#chosen.delete(key);
    this.#set(this.#files.filter((it) => it.key !== key));
    if (file.uploaded) {
      this.#api.removeAttachment(this.#id, file.uploaded.id).catch(() => undefined); // The server removes it later anyway.
    }
  }

  /** Takes all files back, such as when an edit is cancelled. */
  clear() {
    for (const { key } of this.#files) this.remove(key);
  }

  /** The uploaded files, for the message that is sent now; the draft is empty afterwards. */
  take(): Attachment[] {
    const uploaded = this.#files.flatMap((file) => (file.uploaded ? [file.uploaded] : []));
    this.#chosen.clear();
    this.#set([]);
    return uploaded;
  }

  /** Stops the uploads, also the waiting ones. Uploaded files stay on the server until it removes them. */
  close() {
    for (const upload of this.#uploads.values()) upload.abort();
    this.#uploads.clear();
    this.#chosen.clear();
  }

  async #upload(key: string, file: File) {
    const stop = new AbortController();
    this.#uploads.set(key, stop);
    try {
      const uploaded = await this.#attempts(key, file, stop.signal);
      if (stop.signal.aborted) {
        this.#api.removeAttachment(this.#id, uploaded.id).catch(() => undefined);
        return;
      }
      this.#change(key, { uploaded, progress: 1 });
    } catch (error) {
      if (!stop.signal.aborted) {
        this.#change(key, {
          refused: error instanceof ApiError ? error.type : 'unknown',
          retryable: true,
        });
      }
    } finally {
      if (this.#uploads.get(key) === stop) this.#uploads.delete(key);
    }
  }

  /** Busy (429): nothing was kept, so it tries again after the time asked for. Anything else may have arrived: the
   * user decides. */
  async #attempts(key: string, file: File, signal: AbortSignal): Promise<Attachment> {
    for (let failures = 1; ; failures++) {
      try {
        return await this.#queue.run(signal, () =>
          this.#api.uploadAttachment(
            this.#id,
            file,
            file.name,
            (sent, total) => this.#change(key, { progress: total > 0 ? sent / total : 0 }),
            signal,
          ),
        );
      } catch (error) {
        if (!(error instanceof ApiError) || error.status !== 429 || failures >= busyTries)
          throw error;
        await pause(Math.max(waitAfter(failures, this.#random), error.retryAfter), signal);
        signal.throwIfAborted();
      }
    }
  }

  #change(key: string, change: Partial<DraftFile>) {
    if (!this.#files.some((file) => file.key === key)) return;
    this.#set(this.#files.map((file) => (file.key === key ? { ...file, ...change } : file)));
  }

  #set(files: readonly DraftFile[]) {
    this.#files = files;
    this.#changed();
  }
}
