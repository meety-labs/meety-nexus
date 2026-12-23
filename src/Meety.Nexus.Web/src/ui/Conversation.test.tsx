import { render, screen } from '@testing-library/react';
import type { TimelineState } from '../app';
import { TimelineView, type TimelineActions } from './Conversation';

const timeline: TimelineState = {
  messages: [],
  loaded: true,
  older: false,
  outbox: [],
  gone: false,
  typing: [],
  files: [],
  editFiles: [],
};

const view = (closed?: string) =>
  render(
    <TimelineView
      label="Ada"
      header={null}
      timeline={timeline}
      me="me"
      names={new Map()}
      connected
      placeholder="Message Ada"
      closed={closed}
      actions={{ fileUrl: () => '' } as unknown as TimelineActions}
    />,
  );

test('a conversation that cannot be written in says why instead of offering a composer', () => {
  view('This account was removed.');
  expect(screen.getByRole('status').textContent).toBe('This account was removed.');
  expect(screen.queryByRole('textbox')).toBeNull();
});

test('otherwise the composer is there', () => {
  view();
  expect(screen.getByRole('textbox', { name: 'New message' })).toBeTruthy();
});
