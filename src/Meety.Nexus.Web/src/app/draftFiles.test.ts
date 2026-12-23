import { ApiError, type Api, type Attachment, type ChatMessage, type Progress } from '../protocol';
import { DraftFiles, fileTooLarge, tooManyFiles } from './draftFiles';
import { Outboxes } from './outbox';
import { Timeline } from './timeline';

const limits = { maxFileBytes: 100, maxPerMessage: 2, quotaBytes: 1000 };

const attachment = (id: string, name: string): Attachment => ({
  id,
  name,
  contentType: 'text/plain',
  size: 3,
  width: null,
  height: null,
  available: true,
  inline: false,
});

const file = (name: string, size = 3) =>
  new File([new Uint8Array(size)], name, { type: 'text/plain' });

/** Uploads wait until the test finishes them. */
function fakeApi() {
  const uploads: {
    name: string;
    progress: Progress | undefined;
    signal: AbortSignal | undefined;
    finish: (answer: Attachment | ApiError) => void;
  }[] = [];
  const removed: string[] = [];
  const sent: { text: string; attachments: readonly string[] }[] = [];
  const api = {
    uploadAttachment: (
      _id: string,
      _file: Blob,
      name: string,
      progress?: Progress,
      signal?: AbortSignal,
    ) =>
      new Promise<Attachment>((resolve, reject) =>
        uploads.push({
          name,
          progress,
          signal,
          finish: (answer) => (answer instanceof ApiError ? reject(answer) : resolve(answer)),
        }),
      ),
    removeAttachment: (_id: string, attachmentId: string) => {
      removed.push(attachmentId);
      return Promise.resolve();
    },
    sendMessage: (
      _id: string,
      requestId: string,
      text: string,
      _thread: string | null,
      _signal?: AbortSignal,
      attachments: readonly string[] = [],
    ) => {
      sent.push({ text, attachments });
      return Promise.resolve({ id: requestId, sequence: sent.length, changedIn: 1 } as ChatMessage);
    },
  };
  return { api: api as unknown as Api, uploads, removed, sent };
}

const settle = () => new Promise((resolve) => setTimeout(resolve, 0));

function timeline(api: Api) {
  return new Timeline(
    api,
    () => 0.5,
    'c',
    null,
    () => undefined,
    () => undefined,
    new Outboxes(api, () => 0.5).of('c', null),
  );
}

test('files upload at once, with their progress, and go with the next message', async () => {
  const { api, uploads, sent } = fakeApi();
  const chat = timeline(api);
  chat.attach([file('a.txt'), file('b.txt')], limits);
  expect(chat.state.files.map(({ name, uploaded }) => [name, uploaded])).toEqual([
    ['a.txt', null],
    ['b.txt', null],
  ]);

  uploads[0]?.progress?.(1, 2);
  expect(chat.state.files[0]?.progress).toBe(0.5);
  uploads[0]?.finish(attachment('f1', 'a.txt'));
  await settle();
  chat.send('Here');
  expect(sent).toEqual([]); // Not while one is uploading.

  uploads[1]?.finish(attachment('f2', 'b.txt'));
  await settle();
  chat.send('');
  await settle();
  expect(sent).toEqual([{ text: '', attachments: ['f1', 'f2'] }]);
  expect(chat.state.files).toEqual([]);
  chat.close();
});

test('the limits are kept before anything is uploaded', () => {
  const { api, uploads } = fakeApi();
  const chat = timeline(api);
  chat.attach([file('big.bin', 101), file('a.txt'), file('b.txt'), file('c.txt')], limits);
  expect(chat.state.files.map(({ name, refused }) => [name, refused])).toEqual([
    ['big.bin', fileTooLarge],
    ['a.txt', null],
    ['b.txt', null],
    ['c.txt', tooManyFiles],
  ]);
  expect(uploads.map(({ name }) => name)).toEqual(['a.txt', 'b.txt']);
  chat.close();
});

test('a file taken back stops its upload or goes from the server', async () => {
  const { api, uploads, removed } = fakeApi();
  const chat = timeline(api);
  chat.attach([file('a.txt'), file('b.txt')], limits);
  uploads[0]?.finish(attachment('f1', 'a.txt'));
  await settle();

  const [first, second] = chat.state.files;
  chat.detach(first?.key ?? '');
  chat.detach(second?.key ?? '');
  expect(removed).toEqual(['f1']);
  expect(uploads[1]?.signal?.aborted).toBe(true);
  expect(chat.state.files).toEqual([]);
  chat.close();
});

test('a refused upload says why and waits to be removed', async () => {
  const { api, uploads, sent } = fakeApi();
  const chat = timeline(api);
  chat.attach([file('a.txt')], limits);
  uploads[0]?.finish(new ApiError(409, 'urn:meety-nexus:quota-exceeded'));
  await settle();
  expect(chat.state.files[0]?.refused).toBe('urn:meety-nexus:quota-exceeded');

  chat.send('');
  await settle();
  expect(sent).toEqual([]); // Nothing to send: no text and no uploaded file.
  chat.close();
});

test('a picture gets a small preview while it uploads; other files keep their icon', async () => {
  const { api } = fakeApi();
  const made: string[] = [];
  const draft = new DraftFiles(
    api as unknown as Api,
    'k',
    () => undefined,
    (chosen) => {
      made.push(chosen.name);
      return Promise.resolve(
        chosen.type.startsWith('image/') ? `data:image/webp;base64,${chosen.name}` : null,
      );
    },
  );
  draft.add([new File(['x'], 'beach.png', { type: 'image/png' }), file('notes.txt')], limits);
  await Promise.resolve();
  await Promise.resolve();
  expect(made).toEqual(['beach.png', 'notes.txt']);
  expect(draft.files.map((it) => [it.name, it.preview])).toEqual([
    ['beach.png', 'data:image/webp;base64,beach.png'],
    ['notes.txt', null],
  ]);
});
