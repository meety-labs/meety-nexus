import type { ReactNode } from 'react';

/** Web addresses in a text: with `http://`, `https://` or `www.` at the start. */
const address = /\b(?:https?:\/\/|www\.)[^\s<>"]+/giu;

/** Characters that rather end the sentence than belong to the address. */
const trailing = /[.,;:!?'"*_]+$/u;

/**
 * Plain text in which web addresses can be clicked. They open in a tab of their own, which learns
 * nothing about this page. Nothing else is read as markup.
 */
export function LinkedText({ text }: { text: string }) {
  const parts: ReactNode[] = [];
  let at = 0;
  for (const match of text.matchAll(address)) {
    let link = match[0];
    link = link.replace(trailing, '');
    // A closing bracket belongs to the address only when the address opened it too.
    while (link.endsWith(')') && count(link, '(') < count(link, ')')) {
      link = link.slice(0, -1).replace(trailing, '');
    }
    const href = /^www\./iu.test(link) ? `https://${link}` : link;
    if (!isWebAddress(href)) continue;
    parts.push(text.slice(at, match.index), linkTo(href, link, match.index));
    at = match.index + link.length;
  }
  parts.push(text.slice(at));
  return <>{parts}</>;
}

const count = (text: string, character: string) => text.split(character).length - 1;

function isWebAddress(href: string) {
  try {
    const { protocol, hostname } = new URL(href);
    return (protocol === 'https:' || protocol === 'http:') && hostname.includes('.');
  } catch {
    return false;
  }
}

const linkTo = (href: string, text: string, key: number) => (
  <a key={key} href={href} target="_blank" rel="noopener noreferrer">
    {text}
  </a>
);
