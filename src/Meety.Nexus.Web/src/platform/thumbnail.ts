import type { Thumbnailer } from '../app';

/** Width and height of the longer side, in pixels: enough for a sharp 40-pixel preview on dense screens. */
const side = 96;

/**
 * Draws the picture small, in the browser and without sending it anywhere, as a `data:` address: the page's
 * policy allows those, and the large picture is not kept for it.
 */
export const thumbnail: Thumbnailer = async (file) => {
  if (!file.type.startsWith('image/') || typeof createImageBitmap !== 'function') return null;
  try {
    const bitmap = await createImageBitmap(file);
    const scale = Math.min(1, side / Math.max(bitmap.width, bitmap.height));
    const canvas = document.createElement('canvas');
    canvas.width = Math.max(1, Math.round(bitmap.width * scale));
    canvas.height = Math.max(1, Math.round(bitmap.height * scale));
    canvas.getContext('2d')?.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
    bitmap.close();
    return canvas.toDataURL('image/webp', 0.8);
  } catch {
    return null; // Not a picture after all, or one the browser cannot read.
  }
};
