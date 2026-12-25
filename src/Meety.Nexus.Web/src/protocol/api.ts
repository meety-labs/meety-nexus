import { clientHeader, discoveryPath, isDiscovery, type Discovery } from './discovery';
import { uploader, type Progress, type Uploader } from './upload';
import {
  isAccount,
  isAttachment,
  isAction,
  isCall,
  isChatMessage,
  isContact,
  isConversationDetails,
  isConversationPage,
  isHistory,
  isIdentity,
  isIdText,
  isInvitation,
  isElsewhereLink,
  isJoinLink,
  isListOf,
  isMeeting,
  isMessageChanges,
  isMessagePage,
  isReplyPage,
  isNewCode,
  isObject,
  isOwnDevice,
  isPerson,
  isPictureVersion,
  isSettings,
  isSignInWays,
  isSituation,
} from './contract';
import type {
  ChangeAccountRequest,
  ConfirmEmailRequest,
  EmailRequest,
  EnrolRequest,
  InvitationAnswer,
  InvitationRequest,
  CreateAccountRequest,
  AddMembersRequest,
  ChangeConversationRequest,
  ChangeMemberRequest,
  CreateConversationRequest,
  EditRequest,
  JoinRequest,
  ReactRequest,
  ClearRequest,
  ReadRequest,
  SendRequest,
  TypingRequest,
  RenameDeviceRequest,
  SettingsRequest,
  SignInByEmailRequest,
} from './generated';
import type {
  ActionResult,
  Attachment,
  Call,
  CallAction,
  CallData,
  ChatMessage,
  Contact,
  ConversationDetails,
  ConversationPage,
  Departure,
  ElsewhereLink,
  HistoryRule,
  JoinLink,
  MemberRole,
  MessageChanges,
  MessagePage,
  HistoryPage,
  Meeting,
  MeetingOrder,
  NewCode,
  OwnAccount,
  OwnDevice,
  Person,
  SettingsAnswer,
  SignInAnswer,
  Situation,
  StartOrder,
} from './types';

/** An answer that is no success, or no answer at all (`status` 0). */
export class ApiError extends Error {
  readonly status: number;
  readonly type: string;
  /** How long the server wants to be left alone. */
  readonly retryAfter: number;

  /** Further fields of the problem. */
  readonly extra: Readonly<Record<string, unknown>>;

  constructor(status: number, type: string, retryAfter = 0, extra: Record<string, unknown> = {}) {
    super(`${status} ${type}`);
    this.name = 'ApiError';
    this.status = status;
    this.type = type;
    this.retryAfter = retryAfter;
    this.extra = extra;
  }

  get signedOut() {
    return this.status === 401;
  }

  /** The desktop app takes answers up to a size: the same request gets the same refusal. */
  get tooLarge() {
    return this.type === 'urn:meety-nexus:answer-too-large';
  }
}

export interface ApiOptions {
  /** Empty for the own address, as in a browser. */
  baseUrl?: string;
  /** For programs. A browser uses its cookie. */
  token?: string;
  fetch?: typeof fetch;
  /** For files, with their progress. By default with `fetch` if it is given. */
  upload?: Uploader;
  /** `<kind>/<version>`, such as `desktop/0.2.0`: sent as `Nexus-Client` with the contract, for the server's
   * counts. Nothing else depends on it. */
  client?: string;
}

const answerTimeout = 10_000;
/** Nexus waits for Meety, at most 20 seconds. */
const meetingTimeout = 25_000;

interface ApiRequest {
  content?: unknown;
  /** Sent as it is, instead of `content`. */
  file?: Blob;
  signal?: AbortSignal | undefined;
  timeout?: number;
}

const devices = isListOf('devices', isOwnDevice);
const people = isListOf('users', isPerson);
const contacts = isListOf('users', isContact);
const ids = isListOf('users', isIdText);

export class Api {
  readonly #baseUrl: string;
  readonly #token: string | undefined;
  readonly #fetch: typeof fetch;
  readonly #upload: Uploader;
  readonly #client: string | undefined;

  constructor(options: ApiOptions = {}) {
    this.#baseUrl = options.baseUrl ?? '';
    this.#token = options.token;
    this.#client = options.client === undefined ? undefined : clientHeader(options.client);
    this.#fetch = options.fetch ?? ((...request) => fetch(...request));
    this.#upload = options.upload ?? uploader(options.fetch);
  }

  /** A browser keeps the token in a cookie that this code cannot read. */
  async signIn(code: string, deviceName: string, signal?: AbortSignal): Promise<SignInAnswer> {
    const content: EnrolRequest = { code, deviceName };
    return valid((await this.#json('POST', '/devices', { content, signal })).body, isIdentity);
  }

  /** Whether the code is an invitation that can still be used: until when, and the address the account gets. */
  async checkInvitation(code: string, signal?: AbortSignal): Promise<InvitationAnswer> {
    const content: InvitationRequest = { code };
    return valid(
      (await this.#json('POST', '/invitations/check', { content, signal })).body,
      isInvitation,
    );
  }

  /** Makes the account with an invitation and signs in this device, like `signIn`. */
  async register(
    code: string,
    loginName: string,
    displayName: string,
    deviceName: string,
    signal?: AbortSignal,
  ): Promise<SignInAnswer> {
    const content: CreateAccountRequest = {
      code,
      loginName,
      displayName: displayName.trim() || loginName,
      deviceName,
    };
    return valid((await this.#json('POST', '/accounts', { content, signal })).body, isIdentity);
  }

  /** Whether this server can send a code to the e-mail address of a user. */
  async signInByEmail(signal?: AbortSignal): Promise<boolean> {
    return valid((await this.#json('GET', '/sign-in', { signal })).body, isSignInWays).byEmail;
  }

  /** The answer is the same whether somebody has this address or not. */
  async requestSignInCode(address: string): Promise<void> {
    const content: SignInByEmailRequest = { address };
    await this.#json('POST', '/sign-in/email', { content });
  }

  /** What the server says before anything else: its contract, which clients fit, and where updates come from.
   * `null` for a server from before the document (0.4 and older): use `version()`. */
  async discovery(signal?: AbortSignal): Promise<Discovery | null> {
    const response = await this.#fetch(`${this.#baseUrl}${discoveryPath}`, {
      signal: signal ?? null,
      redirect: 'error',
    }).catch((error: unknown) => {
      if (signal?.aborted) throw error;
      throw new ApiError(0, 'unreachable');
    });
    if (response.status === 404) return null;
    if (!response.ok) throw errorFrom(response);
    return valid(await response.json().catch(() => null), isDiscovery);
  }

  /** The version of the server, which also hands out this client. */
  async version(signal?: AbortSignal): Promise<string> {
    const response = await this.#fetch(`${this.#baseUrl}/version`, {
      signal: signal ?? null,
      cache: 'no-store',
    });
    if (!response.ok) {
      throw errorFrom(response);
    }
    return ((await response.json()) as { version: string }).version;
  }

  /** The version and commit of the server: what tells one build from another, also between two `-dev` builds. */
  async build(signal?: AbortSignal): Promise<string> {
    const response = await this.#fetch(`${this.#baseUrl}/version`, {
      signal: signal ?? null,
      cache: 'no-store',
    });
    if (!response.ok) {
      throw errorFrom(response);
    }
    const { version, commit } = (await response.json()) as { version: string; commit?: string };
    return `${version}+${commit ?? ''}`;
  }

  async me(signal?: AbortSignal): Promise<SignInAnswer> {
    return valid((await this.#json('GET', '/me', { signal })).body, isIdentity);
  }

  /** The devices of the own user, the newest first. */
  async devices(signal?: AbortSignal): Promise<OwnDevice[]> {
    return valid((await this.#json('GET', '/devices', { signal })).body, devices).devices;
  }

  async renameDevice(id: string, name: string): Promise<void> {
    const content: RenameDeviceRequest = { name };
    await this.#json('PATCH', `/devices/${encodeURIComponent(id)}`, { content });
  }

  /** Signs out a device of the own user at once. An unused code stops working. */
  async removeDevice(id: string): Promise<void> {
    await this.#json('DELETE', `/devices/${encodeURIComponent(id)}`, {});
  }

  /** Signs out this device. */
  async signOut(): Promise<void> {
    await this.#json('DELETE', '/devices/current', {});
  }

  /** For another device of the own user. An earlier code stops working. */
  async createCode(): Promise<NewCode> {
    return valid((await this.#json('POST', '/devices/codes', {})).body, isNewCode);
  }

  async search(text: string, signal?: AbortSignal): Promise<Person[]> {
    const path = `/users?search=${encodeURIComponent(text)}`;
    return valid((await this.#json('GET', path, { signal })).body, people).users;
  }

  /** The personal directory, by name. */
  async directory(signal?: AbortSignal): Promise<Contact[]> {
    return valid((await this.#json('GET', '/directory', { signal })).body, contacts).users;
  }

  async addToDirectory(userId: string): Promise<void> {
    await this.#json('PUT', `/directory/${encodeURIComponent(userId)}`, {});
  }

  async removeFromDirectory(userId: string): Promise<void> {
    await this.#json('DELETE', `/directory/${encodeURIComponent(userId)}`, {});
  }

  /** What the user has decided about the account, and what the server offers. */
  async account(signal?: AbortSignal): Promise<OwnAccount> {
    const account = valid((await this.#json('GET', '/account', { signal })).body, isAccount);
    return {
      ...account,
      features: {
        ...account.features,
        invitations: account.features.invitations === true,
        messages: account.features.messages === true,
      },
    };
  }

  async showPresence(showsPresence: boolean): Promise<void> {
    const content: ChangeAccountRequest = { showsPresence };
    await this.#json('PATCH', '/account', { content });
  }

  /** Whether devices are notified of new messages from others. */
  async notifyMessages(notifiesMessages: boolean): Promise<void> {
    const content: ChangeAccountRequest = { notifiesMessages };
    await this.#json('PATCH', '/account', { content });
  }

  /** For the photos sent from now on. */
  async removePhotoLocation(removesPhotoLocation: boolean): Promise<void> {
    const content: ChangeAccountRequest = { removesPhotoLocation };
    await this.#json('PATCH', '/account', { content });
  }

  /** Sends a code there. The present address stays until `confirmEmail`. */
  async requestEmail(address: string): Promise<void> {
    const content: EmailRequest = { address };
    await this.#json('POST', '/account/email', { content });
  }

  async confirmEmail(code: string): Promise<void> {
    const content: ConfirmEmailRequest = { code };
    await this.#json('POST', '/account/email/confirmation', { content });
  }

  /** The new address is not wanted any more. The present one stays. */
  async withdrawEmail(): Promise<void> {
    await this.#json('DELETE', '/account/email/confirmation', {});
  }

  /** The address, and one that waits for its code. */
  async removeEmail(): Promise<void> {
    await this.#json('DELETE', '/account/email', {});
  }

  /** @param file A small PNG or JPEG: see the Client API. */
  async setPicture(file: Blob): Promise<string> {
    return valid((await this.#json('PUT', '/account/picture', { file })).body, isPictureVersion)
      .picture;
  }

  async removePicture(): Promise<void> {
    await this.#json('DELETE', '/account/picture', {});
  }

  /** What gravatar.com has for the own address. It changes nothing: send it with `setPicture`. */
  gravatar(): Promise<Blob> {
    return this.#ask('GET', '/account/gravatar', {}, (response) => response.blob()).then(
      ({ body }) => body as Blob,
    );
  }

  /** The IDs of those who are connected, as far as the user may see it. */
  async presence(signal?: AbortSignal): Promise<string[]> {
    return valid((await this.#json('GET', '/presence', { signal })).body, ids).users;
  }

  /** A meeting without a call, now or for later, perhaps mailed. Whoever has the link can enter, so keep it
   * only in memory. It is not repeated if no answer comes: a meeting that nobody enters ends by itself. */
  async createMeeting(order: MeetingOrder = {}): Promise<Meeting> {
    const { body } = await this.#json('POST', '/meetings', {
      content: order,
      timeout: meetingTimeout,
    });
    return valid(body, isMeeting);
  }

  /** Keys and values that clients keep for the user. Ignore those you do not know. */
  /** The conversations of the user, the most recently active first. `after`: `next` of the page before. */
  async conversations(after?: string | null, signal?: AbortSignal): Promise<ConversationPage> {
    const path = after ? `/conversations?after=${encodeURIComponent(after)}` : '/conversations';
    return valid((await this.#json('GET', path, { signal })).body, isConversationPage);
  }

  async conversation(id: string, signal?: AbortSignal): Promise<ConversationDetails> {
    return valid(
      (await this.#json('GET', conversationPath(id), { signal })).body,
      isConversationDetails,
    );
  }

  /** The one conversation with this user; it is made if there is none. */
  async openDirect(userId: string): Promise<ConversationDetails> {
    const content: CreateConversationRequest = { kind: 'direct', with: userId };
    return valid(
      (await this.#json('POST', '/conversations', { content })).body,
      isConversationDetails,
    );
  }

  /** The own user becomes owner. */
  async createGroup(
    name: string,
    members: string[],
    history: HistoryRule,
  ): Promise<ConversationDetails> {
    const content: CreateConversationRequest = {
      kind: 'group',
      name: name.trim() || null,
      members,
      history,
    };
    return valid(
      (await this.#json('POST', '/conversations', { content })).body,
      isConversationDetails,
    );
  }

  /** `name: ''` removes the name. */
  async changeConversation(id: string, change: ChangeConversationRequest): Promise<void> {
    await this.#json('PATCH', conversationPath(id), { content: change });
  }

  async addMembers(id: string, users: string[]): Promise<void> {
    const content: AddMembersRequest = { users };
    await this.#json('POST', `${conversationPath(id)}/members`, { content });
  }

  async setRole(id: string, userId: string, role: MemberRole): Promise<void> {
    const content: ChangeMemberRequest = { role };
    await this.#json('PATCH', `${conversationPath(id)}/members/${encodeURIComponent(userId)}`, {
      content,
    });
  }

  /** Also to leave: with the own ID. */
  async removeMember(id: string, userId: string): Promise<void> {
    await this.#json('DELETE', `${conversationPath(id)}/members/${encodeURIComponent(userId)}`, {});
  }

  /** The newest page of the conversation, without replies, or the page `before` a sequence. */
  async messages(id: string, page: PageQuery = {}, signal?: AbortSignal): Promise<MessagePage> {
    return valid(
      (await this.#json('GET', `${conversationPath(id)}/messages${pageQuery(page)}`, { signal }))
        .body,
      isMessagePage,
    );
  }

  /** The newest replies of a thread, or those `before` a sequence, with the message they answer. */
  async replies(
    id: string,
    root: string,
    page: PageQuery = {},
    signal?: AbortSignal,
  ): Promise<MessagePage & { root: ChatMessage }> {
    const path = `${conversationPath(id)}/threads/${encodeURIComponent(root)}/replies${pageQuery(page)}`;
    return valid((await this.#json('GET', path, { signal })).body, isReplyPage);
  }

  /** Every message and reply that changed after `position`. */
  async changes(
    id: string,
    position: string,
    limit?: number,
    signal?: AbortSignal,
  ): Promise<MessageChanges> {
    const more = limit === undefined ? '' : `&limit=${limit}`;
    const path = `${conversationPath(id)}/changes?after=${encodeURIComponent(position)}${more}`;
    return valid((await this.#json('GET', path, { signal })).body, isMessageChanges);
  }

  /** Repeat it with the same `requestId` after a lost answer: nothing is sent twice. */
  async sendMessage(
    id: string,
    requestId: string,
    text: string,
    threadId: string | null = null,
    signal?: AbortSignal,
    attachments: readonly string[] = [],
  ): Promise<ChatMessage> {
    const content: SendRequest = { requestId, text };
    if (threadId) content.threadId = threadId;
    if (attachments.length > 0) content.attachments = [...attachments];
    return valid(
      (await this.#json('POST', `${conversationPath(id)}/messages`, { content, signal })).body,
      isChatMessage,
    );
  }

  /**
   * With `attachments`, all files of the message afterwards; without it they stay.
   * @param revision The `contentRevision` that the edit began from.
   * @throws {EditConflict} with the message as it is now, if it changed since.
   */
  async editMessage(
    id: string,
    messageId: string,
    revision: number,
    text: string,
    attachments?: readonly string[],
  ): Promise<ChatMessage> {
    const content: EditRequest = { text, expectedContentRevision: revision };
    if (attachments) content.attachments = [...attachments];
    const path = `${conversationPath(id)}/messages/${encodeURIComponent(messageId)}`;
    try {
      return valid((await this.#json('PATCH', path, { content })).body, isChatMessage);
    } catch (error) {
      if (
        error instanceof ApiError &&
        error.type === editConflict &&
        isChatMessage(error.extra.message)
      ) {
        throw new EditConflict(error.status, error.extra.message);
      }
      throw error;
    }
  }

  /** Puts an emoji on a message, or takes it away; answers with the message. */
  async react(id: string, messageId: string, emoji: string, on: boolean): Promise<ChatMessage> {
    const content: ReactRequest = { emoji, on };
    const path = `${conversationPath(id)}/messages/${encodeURIComponent(messageId)}/reactions`;
    return valid((await this.#json('PUT', path, { content })).body, isChatMessage);
  }

  async deleteMessage(id: string, messageId: string): Promise<void> {
    await this.#json(
      'DELETE',
      `${conversationPath(id)}/messages/${encodeURIComponent(messageId)}`,
      {},
    );
  }

  /** A file to send with a message. Until then only the own user sees it. No time limit: `signal` stops it. */
  async uploadAttachment(
    id: string,
    file: Blob,
    name: string,
    progress?: Progress,
    signal?: AbortSignal,
  ): Promise<Attachment> {
    const answer = await this.#upload({
      url: `${this.#baseUrl}/api/v1${conversationPath(id)}/attachments?name=${encodeURIComponent(name)}`,
      headers: {
        ...this.#authorization(),
        'Content-Type': file.type || 'application/octet-stream',
      },
      body: file,
      signal: signal ?? new AbortController().signal,
      progress,
    }).catch(() => {
      throw new ApiError(0, 'unreachable');
    });
    if (answer.status >= 200 && answer.status < 300) return valid(parse(answer.text), isAttachment);
    const body = (() => {
      try {
        return JSON.parse(answer.text) as { type?: string };
      } catch {
        return {};
      }
    })();
    throw new ApiError(answer.status, body.type ?? 'unknown', retryAfter(answer.retryAfter));
  }

  /** Takes back an own upload that was not sent. */
  async removeAttachment(id: string, attachmentId: string): Promise<void> {
    await this.#json('DELETE', attachmentPath(id, attachmentId), {});
  }

  /** For a link or a picture on the own page: the browser sends its cookie. `inline` shows a picture instead of
   * downloading it. */
  attachmentUrl(id: string, attachmentId: string, inline = false): string {
    return `${this.#baseUrl}/api/v1${attachmentPath(id, attachmentId)}${inline ? '?inline=true' : ''}`;
  }

  /** The other members see for a few seconds that the user is typing. Nothing is saved. */
  async typing(id: string, threadId: string | null = null): Promise<void> {
    const content: TypingRequest = threadId ? { threadId } : {};
    await this.#json('POST', `${conversationPath(id)}/typing`, { content });
  }

  /** On all devices of the user; it only moves forward. */
  /** For everybody: owners of a group, either member of a direct conversation. */
  async deleteConversation(id: string): Promise<void> {
    await this.#json('DELETE', conversationPath(id), {});
  }

  /** For the own user only, on all devices: messages up to `upTo` are no longer shown. */
  async clearConversation(id: string, upTo: number): Promise<void> {
    const content: ClearRequest = { upTo };
    await this.#json('PUT', `${conversationPath(id)}/cleared`, { content });
  }

  async markRead(id: string, upTo: number): Promise<void> {
    const content: ReadRequest = { upTo };
    await this.#json('PUT', `${conversationPath(id)}/read`, { content });
  }

  async settings(signal?: AbortSignal): Promise<SettingsAnswer> {
    return valid((await this.#json('GET', '/settings', { signal })).body, isSettings);
  }

  /** Changes only the named ones; `null` removes one. */
  async changeSettings(
    settings: SettingsRequest['settings'],
    signal?: AbortSignal,
  ): Promise<SettingsAnswer> {
    const content: SettingsRequest = { settings };
    return valid((await this.#json('PATCH', '/settings', { content, signal })).body, isSettings);
  }

  async current(signal?: AbortSignal): Promise<Situation> {
    const { body, sentAt } = await this.#json('GET', '/calls/current', { signal });
    const { revision, settingsVersion, current } = valid(body, isSituation);
    return { revision, settingsVersion, current: withDeadline(current, sentAt) };
  }

  async call(id: string, signal?: AbortSignal): Promise<Call> {
    const { body, sentAt } = await this.#json('GET', `/calls/${encodeURIComponent(id)}`, {
      signal,
    });
    const call = valid(isObject(body) ? body.call : undefined, isCall);
    if (call.id !== id) {
      throw invalidAnswer();
    }
    return withDeadline(call, sentAt);
  }

  /** Calls that are over, newest first.
   * @param wanted `before`: only calls older than the one with this ID. */
  async history(
    wanted: { missedOnly?: boolean; before?: string } = {},
    signal?: AbortSignal,
  ): Promise<HistoryPage> {
    const query = new URLSearchParams();
    if (wanted.missedOnly) {
      query.set('missed', 'true');
    }
    if (wanted.before) {
      query.set('before', wanted.before);
    }
    const path = query.size > 0 ? `/calls?${query}` : '/calls';
    return valid((await this.#json('GET', path, { signal })).body, isHistory);
  }

  /** The missed calls are not new any more. Refused if the history is not the seen one. */
  historySeen(revision: number, signal?: AbortSignal): Promise<ActionResult> {
    return this.#action('/calls/seen', { content: { revision }, signal });
  }

  /** For the own user only. Refused if the history is not the seen one. */
  async clearHistory(revision: number, signal?: AbortSignal): Promise<ActionResult> {
    return toResult(await this.#json('DELETE', `/calls?revision=${revision}`, { signal }));
  }

  start(order: StartOrder, signal?: AbortSignal): Promise<ActionResult> {
    return this.#action('/calls', { content: order, signal });
  }

  act(id: string, action: CallAction, signal?: AbortSignal): Promise<ActionResult> {
    return this.#action(`/calls/${encodeURIComponent(id)}/${action}`, { signal });
  }

  /** The link to the meeting for this device, or what is true now if there is none. Whoever has the
   * link can enter the meeting, so keep it only in memory.
   * @param onLeave What Meety's page does when the person leaves; without it, it closes. */
  async join(
    id: string,
    onLeave?: Departure,
    signal?: AbortSignal,
  ): Promise<JoinLink | ActionResult> {
    const content: JoinRequest | undefined = onLeave ? { onLeave } : undefined;
    const answer = await this.#json('POST', `/calls/${encodeURIComponent(id)}/join`, {
      content,
      signal,
    });
    if (answer.refused !== null) {
      return toResult(answer);
    }
    const { url, alsoElsewhere, expiresInSeconds } = valid(answer.body, isJoinLink);
    // Without a lifetime (or 0) the link is the 15 minutes that Nexus has always given.
    return {
      url,
      alsoElsewhere: alsoElsewhere ?? false,
      expiresInSeconds: expiresInSeconds || 900,
    };
  }

  /** A personal link for another browser, which needs no Nexus, or what is true now if there is none.
   * Anyone with it can join as the user while it is valid: show it on request only. */
  async joinElsewhere(id: string, signal?: AbortSignal): Promise<ElsewhereLink | ActionResult> {
    const answer = await this.#json('POST', `/calls/${encodeURIComponent(id)}/join-elsewhere`, {
      signal,
    });
    if (answer.refused !== null) {
      return toResult(answer);
    }
    const { url, expiresInSeconds } = valid(answer.body, isElsewhereLink);
    return { url, expiresInSeconds };
  }

  /** The stream stays open until `signal` ends it.
   * @param id Random, the same for every attempt of one page: a new stream replaces the earlier one,
   * whose broken connection the server may not have noticed. */
  async events(id: string, signal: AbortSignal): Promise<ReadableStream<Uint8Array>> {
    const response = await this.#send('GET', `/events?stream=${id}`, { signal });
    if (!response.ok || !response.body) {
      throw await problem(response);
    }
    return response.body;
  }

  async #action(
    path: string,
    request: { content?: unknown; signal?: AbortSignal | undefined },
  ): Promise<ActionResult> {
    return toResult(await this.#json('POST', path, request));
  }

  #json(method: string, path: string, request: ApiRequest) {
    return this.#ask(method, path, request, async (response) => {
      const text = await response.text();
      return text ? parse(text) : null; // Nothing to say: 202 and 204.
    });
  }

  async #ask(
    method: string,
    path: string,
    request: ApiRequest,
    read: (response: Response) => Promise<unknown>,
  ) {
    const limit = new AbortController();
    const stop = () => limit.abort();
    const timer = setTimeout(stop, request.timeout ?? answerTimeout);
    request.signal?.addEventListener('abort', stop);
    if (request.signal?.aborted) {
      stop();
    }
    try {
      const sentAt = performance.now();
      const response = await this.#send(method, path, { ...request, signal: limit.signal });
      if (response.ok) {
        return { body: await read(response), sentAt, refused: null };
      }
      // A refusal of an action also says what is true now.
      const body = (await response.json().catch(() => ({}))) as {
        type?: string;
        revision?: number;
      } & Record<string, unknown>;
      if (response.status === 409 && body.revision !== undefined) {
        return { body, sentAt, refused: body.type ?? '' };
      }
      throw errorFrom(response, body.type, body);
    } catch (error) {
      throw error instanceof ApiError ? error : new ApiError(0, 'unreachable');
    } finally {
      clearTimeout(timer);
      request.signal?.removeEventListener('abort', stop);
    }
  }

  /** For every request of the API: the sign-in of a program, and who the client is. */
  #authorization(): Record<string, string> {
    return {
      ...(this.#token ? { Authorization: `Bearer ${this.#token}` } : {}),
      ...(this.#client ? { 'Nexus-Client': this.#client } : {}),
    };
  }

  #send(method: string, path: string, request: ApiRequest) {
    const headers = this.#authorization();
    if (request.file) {
      headers['Content-Type'] = request.file.type;
    } else if (request.content !== undefined) {
      headers['Content-Type'] = 'application/json';
    }
    return this.#fetch(`${this.#baseUrl}/api/v1${path}`, {
      method,
      headers,
      body:
        request.file ?? (request.content === undefined ? null : JSON.stringify(request.content)),
      signal: request.signal ?? null,
      cache: 'no-store',
    });
  }
}

function toResult(answer: { body: unknown; sentAt: number; refused: string | null }): ActionResult {
  const { revision, settingsVersion, current, call } = valid(answer.body, isAction);
  return {
    revision,
    settingsVersion,
    current: withDeadline(current, answer.sentAt),
    call: withDeadline(call, answer.sentAt),
    refused: answer.refused,
  };
}

/** In milliseconds, the longest that `setTimeout` waits. */
const longestTimer = 2_147_483_647;

const invalidAnswer = () => new ApiError(502, 'urn:meety-nexus:invalid-response');

/** The answer has the shape of the description, or it counts as a bad answer of the server. */
function valid<T>(body: unknown, fits: (value: unknown) => value is T): T {
  if (!fits(body)) {
    throw invalidAnswer();
  }
  return body;
}

function parse(text: string): unknown {
  try {
    return JSON.parse(text) as unknown;
  } catch {
    throw invalidAnswer();
  }
}

export async function problem(response: Response) {
  const body: unknown = await response.json().catch(() => ({}));
  const fields = typeof body === 'object' && body !== null ? (body as Record<string, unknown>) : {};
  const type = typeof fields.type === 'string' ? fields.type : undefined;
  return errorFrom(response, type, fields);
}

function errorFrom(response: Response, type = 'unknown', extra: Record<string, unknown> = {}) {
  return new ApiError(
    response.status,
    type,
    retryAfter(response.headers.get('Retry-After')),
    extra,
  );
}

const editConflict = 'urn:meety-nexus:edit-conflict';

/** The message changed after the edit began; `current` is how it is now. */
export class EditConflict extends ApiError {
  readonly current: ChatMessage;

  constructor(status: number, current: ChatMessage) {
    super(status, editConflict);
    this.name = 'EditConflict';
    this.current = current;
  }
}

export interface PageQuery {
  before?: number;
  limit?: number;
}

function pageQuery({ before, limit }: PageQuery) {
  const parts = [
    before !== undefined ? `before=${before}` : '',
    limit !== undefined ? `limit=${limit}` : '',
  ].filter(Boolean);
  return parts.length > 0 ? `?${parts.join('&')}` : '';
}

/** In milliseconds. A longer wait would make the timer fire at once, and the client ask again and again. */
function retryAfter(header: string | null) {
  const seconds = Number(header ?? 0);
  return Number.isFinite(seconds) ? Math.min(Math.max(0, seconds) * 1000, longestTimer) : 0;
}

/** Counts from the moment of sending, so that the client is never later than the server. */
function withDeadline(call: CallData, sentAt: number): Call;
function withDeadline(call: CallData | null, sentAt: number): Call | null;
function withDeadline(call: CallData | null, sentAt: number): Call | null {
  if (!call) {
    return null;
  }
  const { secondsLeft, ...rest } = call;
  return { ...rest, endsAt: secondsLeft === null ? null : sentAt + secondsLeft * 1000 };
}

const conversationPath = (id: string) => `/conversations/${encodeURIComponent(id)}`;

const attachmentPath = (id: string, attachmentId: string) =>
  `${conversationPath(id)}/attachments/${encodeURIComponent(attachmentId)}`;
