import '@testing-library/jest-dom/vitest';

// jsdom has no modal dialogs; these stand in for the browser's (the library checks the real ones in a browser).
HTMLDialogElement.prototype.showModal ??= function showModal(this: HTMLDialogElement) {
  this.setAttribute('open', '');
};
HTMLDialogElement.prototype.close ??= function close(this: HTMLDialogElement) {
  this.removeAttribute('open');
};
