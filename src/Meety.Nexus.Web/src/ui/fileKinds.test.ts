import { kindOf, viewedAs } from './fileKinds';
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

test('files get the icon of their kind', () => {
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
});

test('the viewer shows what the server lets the browser show, and nothing lost', () => {
  const file = (contentType: string, inline = true, available = true) => ({
    id: 'f',
    name: 'f',
    contentType,
    size: 1,
    width: null,
    height: null,
    available,
    inline,
  });
  expect(
    [
      file('image/png'),
      file('video/mp4'),
      file('audio/mpeg'),
      file('image/svg+xml', false),
      file('application/pdf', false),
      file('image/png', true, false),
      // The server decides; an unexpected type is no reason to show it.
      file('application/octet-stream'),
    ].map(viewedAs),
  ).toEqual(['image', 'video', 'audio', null, null, null, null]);
});
