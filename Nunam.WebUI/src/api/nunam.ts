export type SearchMode = 'hybrid' | 'keyword' | 'semantic';
export type FileType = 'document' | 'image' | 'audio' | 'video' | 'other';

export interface SearchParams {
  q: string;
  mode: SearchMode;
  type?: FileType;
  machine?: string;
  ext?: string;
  from?: string;
  to?: string;
  /** Only files with (true) or without (false) an AI description. */
  described?: boolean;
  /** Comma-separated ratings (safe, sensitive, explicit, unrated). */
  safety?: string;
  /** Leave out images rated explicit; the server does unless this is false. */
  safeSearch?: boolean;
  limit?: number;
  offset?: number;
}

export interface SearchResult {
  id: string;
  fileName: string;
  path: string;
  machine: string;
  fileType: FileType;
  extension: string | null;
  sizeBytes: number | null;
  modifiedAt: string | null;
  /** Matched words are wrapped in U+E000 … U+E001. */
  snippet: string | null;
  description: string | null;
  descriptionModel: string | null;
  hasPreview: boolean;
  score: number | null;
  similarity: number | null;
  safety: ImageSafety | null;
}

export interface SearchResponse {
  total: number;
  mode: SearchMode;
  semanticUsed: boolean;
  warning: string | null;
  results: SearchResult[];
}

export interface FileDetails {
  id: string;
  fileName: string;
  path: string;
  machine: string;
  fileType: FileType;
  /** The audio or video format the indexer found in the file's contents, when it looked. */
  mediaType: string | null;
  extension: string | null;
  sizeBytes: number | null;
  createdAt: string | null;
  modifiedAt: string | null;
  indexedAt: string;
  description: string | null;
  descriptionModel: string | null;
  descriptionProvider: string | null;
  describedAt: string | null;
  metadata: Record<string, unknown> | null;
  content: string | null;
  contentLength: number;
  contentTruncated: boolean;
  hasPreview: boolean;
  /** Whether the file can be searched for with like:, for images that look like it. */
  hasImageEmbedding: boolean;
  hasEmbedding: boolean;
  safety: ImageSafety | null;
  safetySource: SafetySource | null;
  safetyScore: number | null;
  /** Whether the file's machine is sending files now, so it can be played or downloaded. */
  canOpen: boolean;
  /** An Office document the server can convert to PDF for the preview. */
  canConvert: boolean;
  /** Faces found in the preview, left to right. */
  faces: FileFace[];
}

export interface MachineSummary {
  id: string;
  name: string;
  hostname: string;
  lastSeen: string | null;
  fileCount: number;
  lastIndexedAt: string | null;
  /** The user may change who can see this machine. */
  canShare: boolean;
}

export type JobKind = 'parse' | 'classify' | 'describe' | 'embed' | 'imageEmbed' | 'faces';

export interface JobCount {
  kind: JobKind;
  status: 'pending' | 'processing' | 'done' | 'failed';
  count: number;
}

export interface IndexStatus {
  totalFiles: number;
  filesByType: Partial<Record<FileType, number>>;
  described: number;
  embedded: number;
  lastIndexedAt: string | null;
  jobs: JobCount[];
  recentFailures: FailedJob[];
  machines: MachineSummary[];
}

export interface FailedJob {
  id: string;
  kind: JobKind;
  machine: string;
  path: string;
  stage: string;
  error: string | null;
  at: string;
}

export class ApiError extends Error {
  readonly status: number;
  /** Per-field validation messages, keyed by the request's camelCase field names. */
  readonly fieldErrors: Record<string, string[]>;
  /** The response's JSON, when it had some. */
  readonly body: unknown;

  constructor(status: number, message: string, fieldErrors: Record<string, string[]> = {}, body?: unknown) {
    super(message);
    this.status = status;
    this.fieldErrors = fieldErrors;
    this.body = body;
  }
}

/** Fired when the API says the session is gone, so the app can return to sign-in. */
export const UNAUTHORIZED_EVENT = 'nunam:unauthorized';

async function request<T>(url: string, init: RequestInit = {}): Promise<T> {
  const response = await fetch(url, {
    ...init,
    credentials: 'same-origin',
    headers: {
      Accept: 'application/json',
      ...(init.body !== undefined && { 'Content-Type': 'application/json' }),
      // The API refuses state-changing requests without it (CSRF protection).
      ...(init.method && init.method !== 'GET' && { 'X-Nunam-Request': '1' }),
      ...init.headers,
    },
  });

  if (response.status === 401 && !url.startsWith('/api/auth/')) {
    window.dispatchEvent(new Event(UNAUTHORIZED_EVENT));
  }

  if (!response.ok) {
    let message = `${response.status} ${response.statusText}`;
    let fieldErrors: Record<string, string[]> = {};
    let body: unknown;
    try {
      const problem = await response.json();
      body = problem;
      fieldErrors = problem.errors ?? {};
      const errors = Object.values(fieldErrors).flat().join(' ');
      message = errors || problem.detail || problem.title || message;
    } catch {
      // Not a problem-details body; the status line is all there is.
    }
    if (response.status === 429) message = 'Too many attempts. Wait a minute and try again.';
    throw new ApiError(response.status, message, fieldErrors, body);
  }

  if (response.status === 204) return undefined as T;
  return response.json() as Promise<T>;
}

const getJson = <T,>(url: string, signal?: AbortSignal) => request<T>(url, { signal });

const send = <T = void,>(method: 'POST' | 'PUT' | 'PATCH' | 'DELETE', url: string, body?: unknown) =>
  request<T>(url, { method, body: body === undefined ? undefined : JSON.stringify(body) });

export function search(params: SearchParams, signal?: AbortSignal): Promise<SearchResponse> {
  const query = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && value !== '') query.set(key, String(value));
  }
  return getJson(`/api/search?${query}`, signal);
}

/** Sends a picture to search with; the token goes in the search box as like:<token> and expires after a while. */
export const uploadSearchPicture = (picture: Blob) =>
  request<{ token: string }>('/api/search/picture', {
    method: 'POST',
    body: picture,
    headers: { 'Content-Type': picture.type || 'application/octet-stream' },
  });

export const getFile = (id: string, signal?: AbortSignal) => getJson<FileDetails>(`/api/files/${id}`, signal);
export async function getFileText(id: string, signal?: AbortSignal): Promise<string> {
  const response = await fetch(`/api/files/${id}/text`, { credentials: 'same-origin', signal });
  if (response.status === 401) window.dispatchEvent(new Event(UNAUTHORIZED_EVENT));
  if (!response.ok) throw new ApiError(response.status, `${response.status} ${response.statusText}`, {});
  return response.text();
}
export const getMachines = (signal?: AbortSignal) => getJson<MachineSummary[]>('/api/machines', signal);
export const getStatus = (signal?: AbortSignal) => getJson<IndexStatus>('/api/status', signal);

export interface JobStage {
  kind: JobKind;
  pending: number;
  processing: number;
  done: number;
  failed: number;
  perSecond: number;
  /** Files the stage applies to, and how many of them have its result. */
  files: number;
  complete: number;
  /** Why the stage isn't running or can't be queued. */
  notice: string | null;
  canManage: boolean;
}

export interface JobsOverview {
  stages: JobStage[];
  /** canManage: the user may queue Parse jobs for it (owner or admin, and it allows remote management). */
  machines: { id: string; name: string; canManage: boolean }[];
  recentFailures: FailedJob[];
}

export type JobAction = 'queue-missing' | 'redo-all' | 'retry-failed' | 'clear-waiting';

export function getJobs(machineId: string | null, failed: JobKind | null, signal?: AbortSignal) {
  const query = new URLSearchParams();
  if (machineId) query.set('machineId', machineId);
  if (failed) query.set('failed', failed);
  return getJson<JobsOverview>(`/api/jobs?${query}`, signal);
}

export const runJobAction = (kind: JobKind, action: JobAction, machineId: string | null) =>
  send<{ affected: number; skipped: string[] }>('POST', `/api/jobs/${kind}/${action}`, { machineId });

export const previewUrl = (id: string, size?: number) =>
  size ? `/api/files/${id}/preview?size=${size}` : `/api/files/${id}/preview`;

export const contentUrl = (id: string, download = false) =>
  download ? `/api/files/${id}/content?download=true` : `/api/files/${id}/content`;

export const pdfUrl = (id: string) => `/api/files/${id}/pdf`;

export const MATCH_START = '';
export const MATCH_END = '';

export type UserRole = 'admin' | 'member';
export type MachineRole = 'owner' | 'member';

export interface UserInfo {
  id: string;
  userName: string;
  displayName: string;
  role: UserRole;
  mustChangePassword: boolean;
}

export interface AuthState {
  setupRequired: boolean;
  user: UserInfo | null;
}

export interface SessionInfo {
  id: string;
  created: string;
  lastSeen: string;
  userAgent: string | null;
  ipAddress: string | null;
  current: boolean;
}

export interface UserSummary {
  id: string;
  userName: string;
  displayName: string;
  role: UserRole;
  disabled: boolean;
  mustChangePassword: boolean;
  lastSignIn: string | null;
  created: string;
}

export interface DirectoryEntry {
  id: string;
  userName: string;
  displayName: string;
}

export interface MachineAccessEntry {
  userId: string;
  userName: string;
  displayName: string;
  role: MachineRole;
}

export const getAuthState = () => getJson<AuthState>('/api/auth/state');
export const setup = (body: { code: string; userName: string; displayName: string; password: string }) =>
  send<UserInfo>('POST', '/api/auth/setup', body);
export const signIn = (body: { userName: string; password: string }) => send<UserInfo>('POST', '/api/auth/sign-in', body);
export const signOut = (everywhere = false) =>
  send('POST', everywhere ? '/api/auth/sign-out?everywhere=true' : '/api/auth/sign-out');
export const changePassword = (body: { currentPassword: string; newPassword: string }) =>
  send<UserInfo>('POST', '/api/auth/password', body);
export const getSessions = () => getJson<SessionInfo[]>('/api/auth/sessions');
export const endSession = (id: string) => send('DELETE', `/api/auth/sessions/${id}`);
export const endOtherSessions = () => send('POST', '/api/auth/sessions/end-others');

export const getUsers = () => getJson<UserSummary[]>('/api/users');
export const getDirectory = () => getJson<DirectoryEntry[]>('/api/users/directory');
export const createUser = (body: { userName: string; displayName: string; role: UserRole; temporaryPassword: string }) =>
  send<UserSummary>('POST', '/api/users', body);
export const updateUser = (id: string, body: { displayName?: string; role?: UserRole; disabled?: boolean }) =>
  send<UserSummary>('PATCH', `/api/users/${id}`, body);
export const resetPassword = (id: string, temporaryPassword: string) =>
  send('POST', `/api/users/${id}/password`, { temporaryPassword });
export const deleteUser = (id: string) => send('DELETE', `/api/users/${id}`);

export const getMachineAccess = (machineId: string) => getJson<MachineAccessEntry[]>(`/api/machines/${machineId}/access`);
export const setMachineAccess = (machineId: string, userId: string, role: MachineRole) =>
  send('PUT', `/api/machines/${machineId}/access/${userId}`, { role });
export const removeMachineAccess = (machineId: string, userId: string) =>
  send('DELETE', `/api/machines/${machineId}/access/${userId}`);

/** A random temporary password for an admin to hand over; the user must change it at first sign-in. */
export function generateTemporaryPassword(): string {
  const alphabet = 'abcdefghjkmnpqrstuvwxyz23456789';
  // Bytes past the last whole multiple of the alphabet are dropped so every letter is equally likely.
  const limit = 256 - (256 % alphabet.length);
  const chars: string[] = [];
  while (chars.length < 15) {
    for (const b of crypto.getRandomValues(new Uint8Array(32))) {
      if (b < limit && chars.length < 15) chars.push(alphabet[b % alphabet.length]);
    }
  }
  return [0, 5, 10].map((i) => chars.slice(i, i + 5).join('')).join('-');
}

export type IndexerState = 'running' | 'scanning' | 'paused';
export type IndexerCommandKind = 'restart' | 'pause' | 'resume' | 'retryFailed';
export type LogLevel = 'trace' | 'debug' | 'information' | 'warning' | 'error' | 'critical';

export interface IndexerListItem {
  machineId: string;
  name: string;
  hostname: string;
  fileCount: number;
  online: boolean;
  state: IndexerState | null;
  reportedAt: string | null;
  version: string | null;
  remoteManagement: boolean;
  queued: number;
  failed: number;
  canManage: boolean;
}

export interface ConfigEntry {
  key: string;
  value: string | null;
  source: 'default' | 'local' | 'remote';
}

export interface IndexerStatusInfo {
  online: boolean;
  reportedAt: string;
  processStartedAt: string;
  startedAt: string;
  version: string;
  operatingSystem: string;
  serviceAccount: string | null;
  state: IndexerState;
  remoteManagement: boolean;
  appliedRevision: number | null;
  scanStartedAt: string | null;
  scanFinishedAt: string | null;
  watchPaths: { path: string; available: boolean; problem: string | null }[];
  /** Only for admins and the machine's owners. */
  config: ConfigEntry[] | null;
}

/** A null field keeps the machine's own value. */
export interface RemoteIndexerSettings {
  machineName?: string | null;
  watchPaths?: string[] | null;
  excludePatterns?: string[] | null;
  skipSystemFolders?: boolean | null;
  maxFileSizeMb?: number | null;
  maxPreviewMb?: number | null;
  enableOcr?: boolean | null;
  ocrLanguage?: string | null;
  parsers?: Record<string, string[]> | null;
  ocrEngine?: string | null;
  pdfRenderer?: string | null;
  safetyCheck?: SafetyCheckMode | null;
  safetyVisionKind?: AIProviderKind | null;
  safetyVisionUrl?: string | null;
  safetyVisionModel?: string | null;
  serveFiles?: boolean | null;
}

export interface IndexerSettingsInfo {
  settings: RemoteIndexerSettings;
  revision: number;
  updatedBy: string;
  updatedAt: string;
}

export interface IndexerCommandInfo {
  id: string;
  kind: IndexerCommandKind;
  status: 'pending' | 'done' | 'failed' | 'rejected';
  requestedBy: string;
  requestedAt: string;
  completedAt: string | null;
  result: string | null;
}

export interface IndexerDetails {
  machineId: string;
  name: string;
  hostname: string;
  fileCount: number;
  lastIndexedAt: string | null;
  canManage: boolean;
  status: IndexerStatusInfo | null;
  jobs: JobCount[];
  /** Jobs settled per second lately; a stage without recent work is absent. */
  rates: { kind: JobCount['kind']; perSecond: number }[];
  settings: IndexerSettingsInfo | null;
  commands: IndexerCommandInfo[] | null;
}

export interface IndexerLogEntry {
  id: string;
  at: string;
  level: LogLevel;
  category: string;
  message: string;
  exception: string | null;
}

export const getIndexers = (signal?: AbortSignal) => getJson<IndexerListItem[]>('/api/indexers', signal);
export const getIndexer = (machineId: string, signal?: AbortSignal) =>
  getJson<IndexerDetails>(`/api/machines/${machineId}/indexer`, signal);
export function getIndexerLogs(machineId: string, options: { level?: LogLevel; before?: string; limit?: number } = {}, signal?: AbortSignal) {
  const query = new URLSearchParams();
  if (options.level) query.set('level', options.level);
  if (options.before) query.set('before', options.before);
  if (options.limit) query.set('limit', String(options.limit));
  return getJson<IndexerLogEntry[]>(`/api/machines/${machineId}/indexer/logs?${query}`, signal);
}
/** Queues a machine's images without a preview and unrecognized files without content to be parsed again. */
export const sendIndexerCommand = (machineId: string, kind: IndexerCommandKind) =>
  send<IndexerCommandInfo>('POST', `/api/machines/${machineId}/indexer/commands`, { kind });
export const saveIndexerSettings = (machineId: string, settings: RemoteIndexerSettings) =>
  send<IndexerSettingsInfo>('PUT', `/api/machines/${machineId}/indexer/settings`, settings);

export type PackageKind = 'msi' | 'deb' | 'rpm';

export interface EnrollmentCreated {
  id: string;
  code: string;
  expiresAt: string;
  /** The packages the server can hand out; without one the install command can't download the indexer. */
  packages: PackageKind[];
}

export interface EnrollmentState {
  id: string;
  expiresAt: string;
  usedAt: string | null;
  machineId: string | null;
}

/** A one-time code for the install command: a new machine, or a new token for `machineId`. */
export const createEnrollment = (body: { machineId?: string; name?: string }) =>
  send<EnrollmentCreated>('POST', '/api/machines/enrollments', body);
export const getEnrollment = (id: string, signal?: AbortSignal) =>
  getJson<EnrollmentState>(`/api/machines/enrollments/${id}`, signal);
export const deleteMachine = (machineId: string) => send('DELETE', `/api/machines/${machineId}`);

export type AIProviderKind = 'ollama' | 'openAICompatible';
export type ImageSafety = 'safe' | 'sensitive' | 'explicit';
export type SafetySource = 'local' | 'vision';
export type SafetyCheckMode = 'off' | 'local' | 'vision';
export type BudgetPeriod = 'total' | 'monthly';

export interface DescribeProvider {
  id: string;
  name: string;
  kind: AIProviderKind;
  baseUrl: string;
  hasApiKey: boolean;
  model: string;
  prompt: string | null;
  maxOutputTokens: number;
  disableReasoning: boolean;
  priority: number;
  concurrency: number;
  takesOverflow: boolean;
  enabled: boolean;
  inputPricePerMillion: number;
  outputPricePerMillion: number;
  budgetUsd: number | null;
  budgetPeriod: BudgetPeriod;
  spentThisPeriod: number;
  spentTotal: number;
  requestsToday: number;
  failuresToday: number;
  lastUsedAt: string | null;
  lastError: string | null;
  lastErrorAt: string | null;
  status: 'ok' | 'disabled' | 'budget' | 'error';
  includePatterns: string[];
  excludePatterns: string[];
  /** The most private rating it may see; null for any image, rated or not. */
  maxSafety: ImageSafety | null;
  requireVisionCheck: boolean;
}

export interface SafetyCheckSettings {
  mode: SafetyCheckMode;
  visionKind: AIProviderKind;
  visionBaseUrl: string | null;
  visionModel: string | null;
  visionPrompt: string;
  localModel: string;
}

export interface AISettings {
  embedding: { provider: AIProviderKind; baseUrl: string; model: string; dimensions: number };
  /** The server can store API keys (it has a secrets key). */
  secretsConfigured: boolean;
  defaultPrompt: string;
  shortPrompt: string;
  providers: DescribeProvider[];
  queue: { pending: number; processing: number; done: number; failed: number };
  describedBy: { model: string | null; provider: string | null; files: number }[];
  safetyCheck: SafetyCheckSettings;
  /** Images with a preview by rating; both null for unrated ones. */
  safety: { safety: ImageSafety | null; source: SafetySource | null; files: number }[];
  classifyQueue: { pending: number; processing: number; done: number; failed: number };
}

export interface DescribeProviderInput {
  name: string;
  kind: AIProviderKind;
  baseUrl: string;
  /** Leave out (undefined) to keep the stored key; an empty string removes it. */
  apiKey?: string;
  model: string;
  prompt: string | null;
  maxOutputTokens: number;
  disableReasoning: boolean;
  priority: number;
  concurrency: number;
  takesOverflow: boolean;
  enabled: boolean;
  inputPricePerMillion: number;
  outputPricePerMillion: number;
  budgetUsd: number | null;
  budgetPeriod: BudgetPeriod;
  includePatterns: string[];
  excludePatterns: string[];
  maxSafety: ImageSafety | null;
  requireVisionCheck: boolean;
}

export interface DescribeTestResult {
  fileName: string;
  path: string;
  text: string | null;
  error: string | null;
  inputTokens: number;
  outputTokens: number;
  costUsd: number;
  seconds: number;
}

export const getAISettings = (signal?: AbortSignal) => getJson<AISettings>('/api/ai', signal);
export const createDescribeProvider = (body: DescribeProviderInput) => send<DescribeProvider>('POST', '/api/ai/providers', body);
export const updateDescribeProvider = (id: string, body: DescribeProviderInput) =>
  send<DescribeProvider>('PUT', `/api/ai/providers/${id}`, body);
export const deleteDescribeProvider = (id: string) => send('DELETE', `/api/ai/providers/${id}`);
export const testDescribeProvider = (id: string) => send<DescribeTestResult>('POST', `/api/ai/providers/${id}/test`);

export interface SafetyCheckInput {
  mode: SafetyCheckMode;
  visionKind: AIProviderKind;
  visionBaseUrl: string | null;
  visionModel: string | null;
}

export interface SafetyTestResult {
  fileName: string;
  path: string;
  safety: ImageSafety | null;
  error: string | null;
  seconds: number;
}

export const updateSafetyCheck = (body: SafetyCheckInput) => send<SafetyCheckSettings>('PUT', '/api/ai/safety-check', body);
export const testSafetyCheck = () => send<SafetyTestResult>('POST', '/api/ai/safety-check/test');

/** A face in a file's preview: its box as fractions of the preview's width and height, and who it is. */
export interface FileFace {
  id: string;
  x: number;
  y: number;
  width: number;
  height: number;
  personId: string | null;
  personName: string | null;
}

export interface PersonSummary {
  id: string;
  name: string | null;
  hidden: boolean;
  /** Photos you can see with this person in them. */
  faces: number;
  coverFaceId: string;
  /** The cover comes from an image rated explicit, as the person has no other face. */
  coverExplicit: boolean;
}

export const faceImageUrl = (id: string, size = 160) => `/api/faces/${id}/image?size=${size}`;
export const getPeople = (hidden = false, signal?: AbortSignal) =>
  getJson<PersonSummary[]>(hidden ? '/api/people?hidden=true' : '/api/people', signal);
/** Rejects with status 409 and the other person when the name is taken; merge them instead. */
export const updatePerson = (id: string, update: { name?: string; hidden?: boolean }) => send('PUT', `/api/people/${id}`, update);
export const mergePeople = (id: string, into: string) => send('POST', `/api/people/${id}/merge`, { into });
/** Puts a face in a person by id, or by name (creating one if no one has it), or in none. */
export const assignFace = (id: string, to: { personId?: string; name?: string }) => send<FileFace>('PUT', `/api/faces/${id}`, to);

export interface FaceSettings {
  enabled: boolean;
  /** Why the AI worker can't find faces; null when it can or hasn't said. */
  workerError: string | null;
  workerReportedAt: string | null;
  images: number;
  scanned: number;
  faces: number;
  people: number;
  named: number;
  queue: { pending: number; processing: number; done: number; failed: number };
}

export interface ImageSearchInfo {
  /** Why the server can't read pictures or words for image search; null when it can. */
  error: string | null;
  images: number;
  embedded: number;
  queue: { pending: number; processing: number; done: number; failed: number };
}

export const getImageSearch = (signal?: AbortSignal) => getJson<ImageSearchInfo>('/api/ai/image-search', signal);

export const getFaceSettings = (signal?: AbortSignal) => getJson<FaceSettings>('/api/ai/faces', signal);
export const saveFaceSettings = (enabled: boolean) => send<FaceSettings>('PUT', '/api/ai/faces', { enabled });
export const deleteFaces = () => send<FaceSettings>('DELETE', '/api/ai/faces');

export interface AssistantInfo {
  available: boolean;
  model: string;
  keepHistory: boolean;
}

export interface AssistantFile {
  file: SearchResult;
  reason: string | null;
}

export type AssistantEvent =
  | { type: 'search'; query: string; total: number }
  | { type: 'read'; query: string }
  | { type: 'answer'; message: string; files: AssistantFile[] }
  | { type: 'saved'; conversationId: string }
  | { type: 'error'; message: string };

export interface AssistantTurn {
  role: 'user' | 'assistant';
  text: string;
}

export interface ConversationSummary {
  id: string;
  title: string;
  updatedAt: string;
}

export interface ConversationMessage {
  role: 'user' | 'assistant';
  text: string;
  searches: string[];
  files: AssistantFile[];
  at: string;
}

export const getAssistant = (signal?: AbortSignal) => getJson<AssistantInfo>('/api/assistant', signal);
export const saveAssistantPreferences = (keepHistory: boolean) =>
  send<AssistantInfo>('PUT', '/api/assistant/preferences', { keepHistory });
export const listConversations = (signal?: AbortSignal) => getJson<ConversationSummary[]>('/api/assistant/conversations', signal);
export const getConversation = (id: string, signal?: AbortSignal) =>
  getJson<{ id: string; title: string; messages: ConversationMessage[] }>(`/api/assistant/conversations/${id}`, signal);
export const deleteConversation = (id: string) => send('DELETE', `/api/assistant/conversations/${id}`);
export const deleteAllConversations = () => send('DELETE', '/api/assistant/conversations');

/** Asks the assistant; each search it runs and then its answer arrive as they happen. */
export async function* askAssistant(
  body: { question: string; history?: AssistantTurn[]; conversationId?: string | null; safeSearch: boolean },
  signal?: AbortSignal,
): AsyncGenerator<AssistantEvent> {
  const response = await fetch('/api/assistant/ask', {
    method: 'POST',
    credentials: 'same-origin',
    headers: { 'Content-Type': 'application/json', Accept: 'application/x-ndjson', 'X-Nunam-Request': '1' },
    body: JSON.stringify(body),
    signal,
  });
  if (response.status === 401) window.dispatchEvent(new Event(UNAUTHORIZED_EVENT));
  if (!response.ok || !response.body) {
    let message = `${response.status} ${response.statusText}`;
    try {
      const problem = await response.json();
      message = Object.values(problem.errors ?? {}).flat().join(' ') || problem.detail || problem.title || message;
    } catch {
      // Not a problem-details body.
    }
    throw new ApiError(response.status, message);
  }

  const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
  let buffer = '';
  for (;;) {
    const { value, done } = await reader.read();
    if (done) break;
    buffer += value;
    let newline;
    while ((newline = buffer.indexOf('\n')) >= 0) {
      const line = buffer.slice(0, newline).trim();
      buffer = buffer.slice(newline + 1);
      if (line) yield JSON.parse(line) as AssistantEvent;
    }
  }
  if (buffer.trim()) yield JSON.parse(buffer) as AssistantEvent;
}

export interface AssistantSettings {
  enabled: boolean;
  kind: AIProviderKind;
  baseUrl: string | null;
  defaultBaseUrl: string;
  model: string;
  hasApiKey: boolean;
  disableReasoning: boolean;
  secretsConfigured: boolean;
  /** The Ask page's model may read the text of the files it finds. */
  askReadsFiles: boolean;
  /** MCP clients may read file text. */
  mcpReadsFiles: boolean;
}

export const getAssistantSettings = (signal?: AbortSignal) => getJson<AssistantSettings>('/api/ai/assistant', signal);
export const saveAssistantSettings = (settings: {
  enabled: boolean;
  kind: AIProviderKind;
  baseUrl: string | null;
  model: string;
  apiKey: string | null;
  disableReasoning: boolean;
  askReadsFiles: boolean;
  mcpReadsFiles: boolean;
}) => send<AssistantSettings>('PUT', '/api/ai/assistant', settings);

export interface AccessToken {
  id: string;
  name: string;
  /** The token's first characters, to tell tokens apart. */
  prefix: string;
  createdAt: string;
  lastUsedAt: string | null;
}

export const listAccessTokens = (signal?: AbortSignal) => getJson<AccessToken[]>('/api/account/tokens', signal);
/** The token itself comes back only here, once. */
export const createAccessToken = (name: string) => send<{ info: AccessToken; token: string }>('POST', '/api/account/tokens', { name });
export const deleteAccessToken = (id: string) => send('DELETE', `/api/account/tokens/${id}`);
export const testAssistant = () =>
  send<{ seconds: number; searches: string[]; message: string | null; files: number; error: string | null }>('POST', '/api/ai/assistant/test');

export interface AuthorizeInfo {
  clientName: string;
  redirectUri: string;
  /** Where the app sends the user back: the one part of the request it can't fake. */
  redirectHost: string;
  canReadFiles: boolean;
}

/** The OAuth authorization request, from the consent page's query string. */
export function authorizeRequest(search: string) {
  const q = new URLSearchParams(search);
  const get = (key: string) => q.get(key) ?? undefined;
  return {
    responseType: get('response_type'),
    clientId: get('client_id'),
    redirectUri: get('redirect_uri'),
    codeChallenge: get('code_challenge'),
    codeChallengeMethod: get('code_challenge_method'),
    state: get('state'),
    scope: get('scope'),
    resource: get('resource'),
  };
}

export const describeAuthorization = (search: string, signal?: AbortSignal) =>
  getJson<AuthorizeInfo>(`/api/oauth/authorize${search}`, signal);
export const decideAuthorization = (search: string, approve: boolean) =>
  send<{ redirectTo: string }>('POST', '/api/oauth/authorize', { request: authorizeRequest(search), approve });

export interface ConnectedApp {
  id: string;
  name: string;
  redirectHost: string;
  connectedAt: string;
  lastUsedAt: string | null;
}

export const listConnectedApps = (signal?: AbortSignal) => getJson<ConnectedApp[]>('/api/account/apps', signal);
export const disconnectApp = (id: string) => send('DELETE', `/api/account/apps/${id}`);

export interface UsageRest {
  items: number;
  bytes: number;
  files: number;
}

export interface UsageEntry {
  /** The name in its folder; for a watch folder, its full path. */
  name: string;
  isFolder: boolean;
  bytes: number;
  files: number;
  fileType: FileType | null;
  fileId: string | null;
  /** A folder's own largest entries, one level down. */
  entries: UsageEntry[] | null;
  rest: UsageRest | null;
  /** Set on machines and their watch folders when every machine is listed. */
  machineId?: string | null;
}

export interface UsageType {
  /** Lower case with its dot, or empty for files without one. */
  extension: string;
  fileType: FileType;
  bytes: number;
  files: number;
}

/**
 * A folder's size, summed from the indexed files under it; `path` is null for a machine's watch folders,
 * and `machineId` too for every machine, listed as entries.
 */
export interface DiskUsage {
  machineId: string | null;
  machine: string | null;
  path: string | null;
  root: string | null;
  separator: string;
  bytes: number;
  files: number;
  entries: UsageEntry[];
  rest: UsageRest | null;
  types: UsageType[];
  otherTypes: UsageRest | null;
}

function usageQuery(machineId: string | null, path: string | null) {
  const query = new URLSearchParams();
  if (machineId) query.set('machineId', machineId);
  if (path) query.set('path', path);
  return query;
}

export const getDiskUsage = (machineId: string | null, path: string | null, signal?: AbortSignal) =>
  getJson<DiskUsage>(`/api/usage?${usageQuery(machineId, path)}`, signal);

export function getLargestFiles(machineId: string | null, path: string | null, limit: number, signal?: AbortSignal) {
  const query = usageQuery(machineId, path);
  query.set('limit', String(limit));
  return getJson<SearchResult[]>(`/api/usage/largest?${query}`, signal);
}
