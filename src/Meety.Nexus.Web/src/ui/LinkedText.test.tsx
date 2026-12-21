import { render } from '@testing-library/react';
import { expect, test } from 'vitest';
import { LinkedText } from './LinkedText';

const links = (text: string) => {
  const { container } = render(
    <p>
      <LinkedText text={text} />
    </p>,
  );
  return {
    text: container.textContent,
    links: [...container.querySelectorAll('a')].map((link) => [
      link.textContent,
      link.getAttribute('href'),
      link.getAttribute('target'),
      link.getAttribute('rel'),
    ]),
  };
};

test('web addresses can be clicked and open in a tab of their own', () => {
  const shown = links('See https://example.com/a?b=1, or www.example.org.');
  expect(shown.text).toBe('See https://example.com/a?b=1, or www.example.org.');
  expect(shown.links).toEqual([
    ['https://example.com/a?b=1', 'https://example.com/a?b=1', '_blank', 'noopener noreferrer'],
    ['www.example.org', 'https://www.example.org', '_blank', 'noopener noreferrer'],
  ]);
});

test('brackets belong to an address only when it opens them', () => {
  expect(
    links('(see https://en.wikipedia.org/wiki/Tea_(drink))').links.map(([text]) => text),
  ).toEqual(['https://en.wikipedia.org/wiki/Tea_(drink)']);
  expect(links('(at http://example.com)').links.map(([text]) => text)).toEqual([
    'http://example.com',
  ]);
});

test('nothing else becomes a link or markup', () => {
  for (const text of [
    'javascript:alert(1)',
    'mailto:a@b.c',
    '<a href="x">x</a>',
    'http://localhost',
    'file.txt',
  ]) {
    const shown = links(text);
    expect(shown.links).toEqual([]);
    expect(shown.text).toBe(text);
  }
});
