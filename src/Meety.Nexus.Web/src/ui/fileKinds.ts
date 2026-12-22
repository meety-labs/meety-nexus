import type { AttachmentKind } from '@meety-labs/ui';

/** The pictures that the server sends to be shown; the others come as downloads. */
const shown = new Set(['image/png', 'image/jpeg', 'image/gif', 'image/webp']);

export const showsInline = (contentType: string) => shown.has(contentType);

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
