import { render, screen } from '@testing-library/react';
import type { Client, ConversationDetails } from '../app';
import { ConversationActions } from './ConversationActions';

const person = (id: string) => ({ id, loginName: id, displayName: id, picture: null });

const group = (role: 'owner' | 'member'): ConversationDetails => ({
  id: 'g',
  kind: 'group',
  name: 'Club',
  history: 'joined',
  role,
  members: [
    { user: person('a'), role, joinedAt: '2026-12-21T09:00:00Z' },
    { user: person('b'), role: 'owner', joinedAt: '2026-12-21T09:00:00Z' },
  ],
  visibleAfter: 0,
  readUpTo: 0,
  lastSequence: 0,
  version: 1,
  createdAt: '2026-12-21T09:00:00Z',
});

const shown = (details: ConversationDetails) => {
  render(
    <ConversationActions
      client={{} as Client}
      id="g"
      details={details}
      me="a"
      connected
      onGone={() => undefined}
    />,
  );
  return screen.getAllByRole('button').map((button) => button.textContent);
};

test('in a group, members leave and clear; only owners delete it for everybody', () => {
  expect(shown(group('member'))).toEqual(['Leave', 'Clear history']);
});

test('owners of a group can delete it', () => {
  expect(shown(group('owner'))).toEqual(['Leave', 'Clear history', 'Delete conversation']);
});
