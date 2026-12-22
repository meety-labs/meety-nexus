/** A file to save, with the name to save it under. */
export interface Saved {
  href: string;
  name: string;
}

/** Between two downloads, so that browsers take each; they may ask once whether the page may save several. */
const pause = 250;

/** Saves files as a link with `download` would, one after the other. */
export function download(files: readonly Saved[]) {
  files.forEach(({ href, name }, index) => {
    const save = () => {
      const link = document.createElement('a');
      link.href = href;
      link.download = name;
      link.rel = 'noopener';
      link.hidden = true;
      document.body.append(link);
      link.click();
      link.remove();
    };
    if (index === 0) save();
    else window.setTimeout(save, index * pause);
  });
}
