// Parts of a `Platform` for any page in a browser engine: ringing sounds and notifications of the
// system. A program that shows the client in its own window can use them too.
export { BrowserNotifications } from '../platform/notifications';
export { BrowserSound } from '../platform/sound';
export { isSeen, onSeen } from '../platform/seen';
