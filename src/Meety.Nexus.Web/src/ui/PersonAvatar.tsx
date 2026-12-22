import { Avatar } from '@meety-labs/ui';
import { pictureAddress } from './contactView';

/**
 * A person with their picture, or with initials. The address is the same wherever the client runs:
 * its page reaches the Client API at its own address. Servers before 0.5 send no `picture`.
 */
export function PersonAvatar({
  person: { id, displayName, picture },
  online,
  size,
  shape,
}: {
  person: { id: string; displayName: string; picture?: string | null };
  /** Known to be connected. Say it in a text, too. */
  online?: boolean;
  size?: 'compact' | 'small' | 'large';
  /** Round in a stack of several people. */
  shape?: 'round';
}) {
  return (
    <Avatar
      name={displayName}
      toneKey={id}
      size={size}
      shape={shape}
      online={online}
      picture={pictureAddress(id, picture)}
    />
  );
}
