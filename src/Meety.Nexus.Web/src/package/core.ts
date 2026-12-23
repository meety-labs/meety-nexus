// The communication Core of Nexus clients: sign-in, calls, history, devices and settings, with the
// rules of the Client API. It uses no React and nothing of the page (no window or document): the
// place it runs in comes in through `Platform`. `scripts/pack-client.mjs` checks that it imports
// nothing outside itself.
export {
  Client,
  ringTones,
  type ClientState,
  type HistoryState,
  type Notifications,
  type Platform,
  type Ringing,
  type RingTone,
  type ShownCall,
  type Sound,
} from '../app';
export {
  Api,
  ApiError,
  isOver,
  type ApiOptions,
  compareVersions,
  contract,
  discoveryPath,
  fit,
  isDiscovery,
  type ClientKind,
  type ClientRelease,
  type Discovery,
  type Download,
  type Fit,
  type Call,
  type CallAction,
  type CallType,
  type Contact,
  type NewCode,
  type OwnAccount,
  type OwnDevice,
  type PastCall,
  type Person,
} from '../protocol';
