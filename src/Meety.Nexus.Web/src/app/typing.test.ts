import { placeOf, TypingBoard, typingShown } from './typing';

beforeEach(() => vi.useFakeTimers());
afterEach(() => vi.useRealTimers());

function board() {
  let now = 0;
  const changed = vi.fn();
  const typing = new TypingBoard(() => now, changed);
  const later = (time: number) => {
    now += time;
    vi.advanceTimersByTime(time);
  };
  return { typing, changed, later };
}

const chat = placeOf('c', null);
const thread = placeOf('c', 'm1');

test('a notice counts for a while, per place, and its end is told', () => {
  const { typing, changed, later } = board();
  typing.notice(chat, 'bob');
  typing.notice(thread, 'ann');
  expect([typing.at(chat), typing.at(thread)]).toEqual([['bob'], ['ann']]);
  later(typingShown - 1);
  typing.notice(chat, 'bob'); // Repeated: counts again from now.
  later(1);
  expect([typing.at(chat), typing.at(thread)]).toEqual([['bob'], []]);
  changed.mockClear();
  later(typingShown);
  expect(typing.at(chat)).toEqual([]);
  expect(changed).toHaveBeenCalled();
});

test('a message ends the typing of its writer, and a late notice is ignored', () => {
  const { typing, later } = board();
  typing.notice(chat, 'bob');
  typing.wrote(chat, ['bob'], true);
  expect(typing.at(chat)).toEqual([]);
  typing.notice(chat, 'bob');
  expect(typing.at(chat)).toEqual([]);
  later(2_000);
  typing.notice(chat, 'bob');
  expect(typing.at(chat)).toEqual(['bob']);
});

test('what was there before is not late, and clearing forgets everything', () => {
  const { typing } = board();
  typing.wrote(chat, ['bob'], false);
  typing.notice(chat, 'bob');
  expect(typing.at(chat)).toEqual(['bob']);
  typing.clear();
  expect(typing.at(chat)).toEqual([]);
});
