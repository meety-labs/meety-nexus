import { kindOf, showsInline } from './fileKinds';
import { filesText, sizeText } from './texts';

test('sizes read as people say them', () => {
  expect(
    [0, 999, 1000, 1500, 12_345, 3_400_000, 25 * 1024 * 1024, 2 * 1024 ** 3].map(sizeText),
  ).toEqual(['0 bytes', '999 bytes', '1 KB', '1.5 KB', '12 KB', '3.4 MB', '26 MB', '2.1 GB']);
});

test('a message with files only shows them in the list', () => {
  expect(filesText(['plan.png'])).toBe('📎 plan.png');
  expect(filesText(['a', 'b', 'c'])).toBe('📎 3 files');
});

test('files get the icon of their kind, and only safe pictures are shown', () => {
  expect(
    [
      'image/png',
      'video/mp4',
      'audio/ogg',
      'application/pdf',
      'text/plain',
      'application/zip',
      'application/x-msdownload',
    ].map(kindOf),
  ).toEqual(['image', 'video', 'audio', 'document', 'document', 'archive', 'file']);
  expect(
    ['image/png', 'image/jpeg', 'image/gif', 'image/webp', 'image/svg+xml', 'text/html'].map(
      showsInline,
    ),
  ).toEqual([true, true, true, true, false, false]);
});
