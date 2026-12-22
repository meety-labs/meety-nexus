import { useEffect, useState } from 'react';
import type { Person } from '../app';
import { problemText } from './texts';

const shortestSearch = 2;
const typingPause = 250;

/** What the list shows for a search. Every answer belongs to the query it was asked for. */
export type SearchView =
  | { status: 'off' }
  /** Asked, not answered: `earlier` are the people found for an earlier query, if any. */
  | { status: 'searching'; query: string; earlier: readonly Person[] | null }
  | { status: 'found'; query: string; people: readonly Person[] }
  | { status: 'failed'; query: string; problem: string };

type Answer = { query: string; people: readonly Person[]; problem: string };

/**
 * Searches after a short pause in typing. A newer query, or leaving, cancels the request on its way;
 * a late answer to an older query is never shown as the answer to the present one.
 */
export function useContactSearch(
  text: string,
  search: (query: string, signal: AbortSignal) => Promise<Person[]>,
): SearchView {
  const query = text.trim();
  const [answer, setAnswer] = useState<Answer | null>(null);

  useEffect(() => {
    if (query.length < shortestSearch) {
      return;
    }
    const stop = new AbortController();
    const keep = (people: readonly Person[], problem: string) => {
      if (!stop.signal.aborted) {
        setAnswer({ query, people, problem });
      }
    };
    const timer = setTimeout(() => {
      search(query, stop.signal).then(
        (people) => keep(people, ''),
        (error: unknown) => keep([], problemText(error)),
      );
    }, typingPause);
    return () => {
      clearTimeout(timer);
      stop.abort();
    };
  }, [search, query]);

  if (query.length < shortestSearch) {
    return { status: 'off' };
  }
  if (answer?.query !== query) {
    return {
      status: 'searching',
      query,
      earlier: answer && !answer.problem ? answer.people : null,
    };
  }
  return answer.problem
    ? { status: 'failed', query, problem: answer.problem }
    : { status: 'found', query, people: answer.people };
}
