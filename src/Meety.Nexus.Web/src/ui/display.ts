import { useLayoutEffect, useState } from 'react';

export const sizes = ['small', 'default', 'large', 'larger'] as const;
export type Size = (typeof sizes)[number];

/** How much larger than the design. */
const scales: Record<Size, number> = { small: 0.9, default: 1, large: 1.15, larger: 1.3 };

/** How much larger messages are than the other text: steps of their own, as reading them is the point. */
const messageScales: Record<Size, number> = { small: 0.9, default: 1, large: 1.2, larger: 1.4 };

/** How large things are, and whether the buttons of a message always show. Only this browser: a
 * phone and a large screen need other sizes. */
export interface Display {
  text: Size;
  /** Of messages and of what is written, on top of `text`. */
  messages: Size;
  zoom: Size;
  messageButtons: boolean;
}

const keys = {
  text: 'nexus.textsize',
  messages: 'nexus.messagesize',
  zoom: 'nexus.displaysize',
  buttons: 'nexus.messagebuttons',
};

function read(key: string) {
  try {
    return localStorage.getItem(key);
  } catch {
    return null;
  }
}

function write(key: string, value: string | null) {
  try {
    if (value === null) {
      localStorage.removeItem(key);
    } else {
      localStorage.setItem(key, value);
    }
  } catch {
    // Then it lasts until the page is closed.
  }
}

const sizeOf = (value: string | null): Size => sizes.find((size) => size === value) ?? 'default';

function stored(): Display {
  return {
    text: sizeOf(read(keys.text)),
    messages: sizeOf(read(keys.messages)),
    zoom: sizeOf(read(keys.zoom)),
    messageButtons: read(keys.buttons) === 'always',
  };
}

/** The chosen sizes. The text sizes and the buttons apply to the page as a whole (on html); the
 * display size is for a ZoomScope. Applied before the browser paints, so that nothing jumps. */
export function useDisplay() {
  const [display, setDisplay] = useState(stored);

  useLayoutEffect(() => {
    const root = document.documentElement;
    if (display.text === 'default') {
      root.style.removeProperty('--mn-font-scale');
    } else {
      root.style.setProperty('--mn-font-scale', String(scales[display.text]));
    }
    if (display.messages === 'default') {
      root.style.removeProperty('--mn-message-scale');
    } else {
      root.style.setProperty('--mn-message-scale', String(messageScales[display.messages]));
    }
    if (display.messageButtons) {
      root.dataset.mnMessageActions = 'always';
    } else {
      delete root.dataset.mnMessageActions;
    }
  }, [display]);

  const choose = (change: Partial<Display>) => {
    const next = { ...display, ...change };
    setDisplay(next);
    write(keys.text, next.text === 'default' ? null : next.text);
    write(keys.messages, next.messages === 'default' ? null : next.messages);
    write(keys.zoom, next.zoom === 'default' ? null : next.zoom);
    write(keys.buttons, next.messageButtons ? 'always' : null);
  };
  return { display, zoom: scales[display.zoom], choose } as const;
}
