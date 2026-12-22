import { ApiError, type Api, type Attachment, type AttachmentLimits } from '../protocol';
import type { Thumbnailer } from './platform';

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
  /** The problem type of a refusal: it waits to be removed. */
  refused: string | null;
  /** A small picture of a picture, made here before it is sent. */
  preview: string | null;
}

/** Refused here already: the server would refuse it, too. */
export const fileTooLarge = 'urn:meety-nexus:file-too-large';
export const tooManyFiles = 'urn:meety-nexus:too-many-attachments';

/**
 * The files of the next message in one conversation: uploaded as soon as they are chosen, so that sending only names
 * them. What is taken back goes from the server, too; what is never sent the server removes by itself.
 */
export class DraftFiles {
  readonly #api: Api;
  readonly #id: string;
  readonly #changed: () => void;
  readonly #thumbnail: Thumbnailer;
  readonly #uploads = new Map<string, AbortController>();
  #files: readonly DraftFile[] = [];

  constructor(
    api: Api,
    id: string,
    changed: () => void,
    makeThumbnail: Thumbnailer = () => Promise.resolve(null),
  ) {
    this.#api = api;
    this.#id = id;
    this.#changed = changed;
    this.#thumbnail = makeThumbnail;
  }

  get files() {
    return this.#files;
  }

  /** Sending waits for these. */
  get uploading() {
    return this.#files.some((file) => file.uploaded === null && file.refused === null);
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
        preview: null,
      };
      return [draft, file];
    });
    this.#set([...this.#files, ...added.map(([draft]) => draft)]);
    for (const [draft, file] of added) {
      if (draft.refused === null) void this.#upload(draft.key, file);
      void this.#thumbnail(file).then(
        (preview) => preview && this.#change(draft.key, { preview }),
        () => undefined,
      );
    }
  }

  /** Takes a file back: stops its upload, or removes it from the server. */
  remove(key: string) {
    const file = this.#files.find((it) => it.key === key);
    if (!file) return;
    this.#uploads.get(key)?.abort();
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
    this.#set([]);
    return uploaded;
  }

  /** Stops the uploads. Uploaded files stay on the server until it removes them. */
  close() {
    for (const upload of this.#uploads.values()) upload.abort();
    this.#uploads.clear();
  }

  async #upload(key: string, file: File) {
    const stop = new AbortController();
    this.#uploads.set(key, stop);
    try {
      const uploaded = await this.#api.uploadAttachment(
        this.#id,
        file,
        file.name,
        (sent, total) => this.#change(key, { progress: total > 0 ? sent / total : 0 }),
        stop.signal,
      );
      if (stop.signal.aborted) {
        this.#api.removeAttachment(this.#id, uploaded.id).catch(() => undefined);
        return;
      }
      this.#change(key, { uploaded, progress: 1 });
    } catch (error) {
      if (!stop.signal.aborted) {
        this.#change(key, { refused: error instanceof ApiError ? error.type : 'unknown' });
      }
    } finally {
      this.#uploads.delete(key);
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
