import type { AttachmentKind } from '@meety-labs/ui';
import type { Attachment } from '../app';

const archives = [
  'zip',
  'x-7z-compressed',
  'x-rar-compressed',
  'vnd.rar',
  'gzip',
  'x-tar',
  'x-bzip2',
];

/** For the icon of a file. */
export function kindOf(contentType: string): AttachmentKind {
  const [group = '', subtype = ''] = contentType.split('/');
  if (group === 'image' || group === 'video' || group === 'audio') return group;
  if (archives.includes(subtype)) return 'archive';
  if (
    group === 'text' ||
    subtype === 'pdf' ||
    subtype.startsWith('msword') ||
    subtype.startsWith('vnd.ms-') ||
    subtype.startsWith('vnd.openxmlformats') ||
    subtype.startsWith('vnd.oasis.opendocument')
  ) {
    return 'document';
  }
  return 'file';
}

/** How the viewer shows a file, if the server lets the browser show it; else it is only downloaded. */
export function viewedAs({ contentType, inline, available }: Attachment) {
  if (!inline || !available) return null;
  const kind = kindOf(contentType);
  return kind === 'image' || kind === 'video' || kind === 'audio' ? kind : null;
}
