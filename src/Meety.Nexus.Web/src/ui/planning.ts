const two = (value: number) => String(value).padStart(2, '0');

/** A time on this device with its offset, as the server wants it: `2027-01-14T09:30:00+01:00`. */
function localIso(date: Date) {
  const offset = -date.getTimezoneOffset();
  const sign = offset < 0 ? '-' : '+';
  return (
    `${date.getFullYear()}-${two(date.getMonth() + 1)}-${two(date.getDate())}` +
    `T${two(date.getHours())}:${two(date.getMinutes())}:00` +
    `${sign}${two(Math.floor(Math.abs(offset) / 60))}:${two(Math.abs(offset) % 60)}`
  );
}

export type Plan =
  | { startsAt: string; endsAt: string }
  /** The time does not exist that day (the clock goes forward) or exists twice (it goes back). It is
   * refused rather than guessed, as Meety does on its own page. */
  | { problem: 'skipped' | 'repeated'; time: string };

/** Clock shifts are 30 or 60 minutes. */
const shifts = [-60, -30, 30, 60].map((minutes) => minutes * 60_000);

/** The instant at which this device's clock shows the wall time, or why there is not exactly one. */
function wallTime(year: number, month: number, day: number, hours: number, minutes: number) {
  const at = new Date(year, month - 1, day, hours, minutes);
  const shows = (date: Date) =>
    date.getFullYear() === at.getFullYear() &&
    date.getMonth() === at.getMonth() &&
    date.getDate() === at.getDate() &&
    date.getHours() === hours &&
    date.getMinutes() === minutes;
  if (at.getHours() !== hours || at.getMinutes() !== minutes) {
    return 'skipped' as const;
  }
  if (shifts.some((shift) => shows(new Date(at.getTime() + shift)))) {
    return 'repeated' as const;
  }
  return at;
}

/** What the form shows first: the next full hour, for an hour. Before 23:00 that is today. */
export function proposal(now: Date) {
  const start = new Date(now.getFullYear(), now.getMonth(), now.getDate(), now.getHours() + 1);
  const clock = (hours: number) => `${two(hours % 24)}:00`;
  return {
    day: `${start.getFullYear()}-${two(start.getMonth() + 1)}-${two(start.getDate())}`,
    from: clock(start.getHours()),
    to: clock(start.getHours() + 1),
  };
}

/** Whether the times in the form still lie ahead, so that they are worth keeping as a draft. */
export function ahead(day: string, from: string, to: string, now: Date) {
  const plan = planTimes(day, from, to);
  return plan !== null && 'startsAt' in plan && new Date(plan.startsAt) > now;
}

/** From the fields of the form: a day and two clock times. An end before the start is on the next day. */
export function planTimes(day: string, from: string, to: string): Plan | null {
  const [year = 0, month = 0, date = 0] = day.split('-').map(Number);
  if (!year || !month || !date || !/^\d\d:\d\d$/.test(from) || !/^\d\d:\d\d$/.test(to)) {
    return null;
  }
  const clock = (time: string) => time.split(':').map(Number) as [number, number];
  const start = wallTime(year, month, date, ...clock(from));
  const end = wallTime(year, month, date + (to <= from ? 1 : 0), ...clock(to));
  if (typeof start === 'string') {
    return { problem: start, time: from };
  }
  if (typeof end === 'string') {
    return { problem: end, time: to };
  }
  return { startsAt: localIso(start), endsAt: localIso(end) };
}

export const planProblemText = ({
  problem,
  time,
}: {
  problem: 'skipped' | 'repeated';
  time: string;
}) =>
  problem === 'skipped'
    ? `${time} does not exist that day: the clock goes forward. Choose another time.`
    : `${time} comes twice that day: the clock goes back. Choose another time.`;

/** Addresses separated by commas, semicolons or spaces. */
export const addresses = (text: string) =>
  text
    .split(/[\s,;]+/)
    .map((address) => address.trim())
    .filter(Boolean);

export function periodText(startsAt: string, endsAt: string) {
  const start = new Date(startsAt);
  const end = new Date(endsAt);
  const day = (date: Date) =>
    date.toLocaleDateString(undefined, { weekday: 'short', day: 'numeric', month: 'short' });
  const clock = (date: Date) => date.toLocaleTimeString(undefined, { timeStyle: 'short' });
  if (start.toDateString() === end.toDateString()) {
    return `${day(start)}, ${clock(start)}–${clock(end)}`;
  }
  return `${day(start)}, ${clock(start)} – ${day(end)}, ${clock(end)}`;
}
