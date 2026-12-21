import { Connection, type ConnectionEvents } from './connection';

interface Opened {
  signal: AbortSignal;
  send(text: string): void;
  cancelled: boolean;
}

/** Streams that the test feeds; each attempt to open one is remembered. */
function streams() {
  const opened: Opened[] = [];
  const open = (signal: AbortSignal) => {
    const one: Opened = { signal, send: () => undefined, cancelled: false };
    opened.push(one);
    return Promise.resolve(
      new ReadableStream<Uint8Array>({
        start: (controller) => {
          one.send = (text) => controller.enqueue(new TextEncoder().encode(text));
        },
        cancel: () => {
          one.cancelled = true;
        },
      }),
    );
  };
  const at = (index: number) => {
    const one = opened[index];
    if (!one) {
      throw new Error(`No stream ${index} was opened.`);
    }
    return one;
  };
  return { opened, open, at };
}

const events = (): ConnectionEvents & { count: Record<string, number> } => {
  const count: Record<string, number> = {
    sync: 0,
    call: 0,
    presence: 0,
    conversations: 0,
    typing: 0,
    lost: 0,
    signedOut: 0,
  };
  const add = (name: string) => () => void (count[name] = (count[name] ?? 0) + 1);
  return {
    count,
    sync: add('sync'),
    call: add('call'),
    presence: add('presence'),
    conversations: add('conversations'),
    typing: add('typing'),
    lost: add('lost'),
    signedOut: add('signedOut'),
  };
};

const settle = () => new Promise<void>((resolve) => setTimeout(resolve, 0));

/** Node, which runs the tests, with `--expose-gc` (vite.config.ts). */
const node = globalThis as unknown as {
  gc?: () => void;
  process: { memoryUsage(): { heapUsed: number } };
};

const heap = () => {
  if (!node.gc) {
    throw new Error('Run with --expose-gc (vite.config.ts).');
  }
  node.gc();
  node.gc();
  return node.process.memoryUsage().heapUsed;
};

test('a long stream keeps nothing of the events that it has delivered', async () => {
  const { open, at } = streams();
  const news = events();
  const connection = new Connection(open, news, () => 0.5);
  connection.start();
  await settle();
  const stream = at(0);
  stream.send('event: sync\ndata: {}\n\n');
  await settle();
  const batch = 'event: presence\ndata: {}\n\n'.repeat(1_000);
  const feed = async (pieces: number) => {
    for (let i = 0; i < pieces / 1_000; i++) {
      for (let j = 0; j < 1_000; j++) {
        stream.send(batch.slice(j * 26, (j + 1) * 26));
      }
      await settle();
    }
  };
  await feed(10_000); // warming up
  const before = heap();
  await feed(60_000);
  const after = heap();
  expect(news.count.presence).toBe(70_000);
  // Before the correction: about 20 MiB more for 60,000 pieces.
  expect(after - before).toBeLessThan(4 * 1024 * 1024);
  connection.stop();
  await settle();
  expect(stream.cancelled).toBe(true);
}, 30_000);

describe('with a clock of its own', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  test('stopped before the stream is open: it is not read, and nothing else is opened', async () => {
    let release: (stream: ReadableStream<Uint8Array>) => void = () => undefined;
    let signal: AbortSignal | undefined;
    let cancelled = false;
    const connection = new Connection(
      (given) => {
        signal = given;
        return new Promise((resolve) => (release = resolve));
      },
      events(),
      () => 0.5,
    );
    connection.start();
    connection.stop();
    expect(signal?.aborted).toBe(true);
    release(new ReadableStream({ cancel: () => void (cancelled = true) }));
    await vi.advanceTimersByTimeAsync(60_000);
    expect(cancelled).toBe(true);
  });

  test('a stream that stops talking is cancelled, and only then is another one opened', async () => {
    const { opened, open, at } = streams();
    const news = events();
    const connection = new Connection(open, news, () => 0.5);
    connection.start();
    await vi.advanceTimersByTimeAsync(0);
    at(0).send('event: sync\ndata: {}\n\n');
    await vi.advanceTimersByTimeAsync(11_000);
    expect(opened).toHaveLength(1);
    await vi.advanceTimersByTimeAsync(2_000); // silent for more than 12 s
    expect(at(0).cancelled).toBe(true);
    expect(news.count.lost).toBe(1);
    while (opened.length < 2) {
      await vi.advanceTimersByTimeAsync(100);
    }
    expect(opened.filter((one) => !one.cancelled)).toHaveLength(1);
    at(1).send('event: sync\ndata: {}\n\n');
    await vi.advanceTimersByTimeAsync(0);
    expect(news.count.sync).toBe(2);
    connection.stop();
    await vi.advanceTimersByTimeAsync(0);
    expect(at(1).cancelled).toBe(true);
    expect(opened).toHaveLength(2);
  });
});
