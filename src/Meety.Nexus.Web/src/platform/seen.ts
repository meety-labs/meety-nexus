/** Whether somebody looks at this document: visible, and its window has the focus. A window that stays open behind
 * other programs is visible to the browser engine, but nobody reads it. */
export const isSeen = () => document.visibilityState === 'visible' && document.hasFocus();

/** Calls `listener` each time the document comes to be seen. */
export function onSeen(listener: () => void) {
  const changed = () => {
    if (isSeen()) listener();
  };
  document.addEventListener('visibilitychange', changed);
  window.addEventListener('focus', changed);
  return () => {
    document.removeEventListener('visibilitychange', changed);
    window.removeEventListener('focus', changed);
  };
}
