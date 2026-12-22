/** How much of an upload has been sent, in bytes. */
export type Progress = (sent: number, total: number) => void;

export interface UploadRequest {
  url: string;
  headers: Record<string, string>;
  body: Blob;
  signal: AbortSignal;
  progress?: Progress | undefined;
}

export interface UploadAnswer {
  status: number;
  text: string;
  retryAfter: string | null;
}

/** Sends a file. It rejects only when no answer came. */
export type Uploader = (request: UploadRequest) => Promise<UploadAnswer>;

/** With XMLHttpRequest where there is one, as it tells the progress; otherwise with fetch, which does not. */
export function uploader(fetcher?: typeof fetch): Uploader {
  return !fetcher && typeof XMLHttpRequest !== 'undefined'
    ? withXhr
    : (request) => withFetch(fetcher ?? ((...args) => fetch(...args)), request);
}

async function withFetch(fetcher: typeof fetch, request: UploadRequest): Promise<UploadAnswer> {
  const response = await fetcher(request.url, {
    method: 'POST',
    headers: request.headers,
    body: request.body,
    signal: request.signal,
    cache: 'no-store',
  });
  request.progress?.(request.body.size, request.body.size);
  return {
    status: response.status,
    text: await response.text(),
    retryAfter: response.headers.get('Retry-After'),
  };
}

function withXhr({ url, headers, body, signal, progress }: UploadRequest): Promise<UploadAnswer> {
  return new Promise((resolve, reject) => {
    const xhr = new XMLHttpRequest();
    xhr.open('POST', url);
    for (const [name, value] of Object.entries(headers)) xhr.setRequestHeader(name, value);
    xhr.upload.onprogress = (event) => progress?.(event.loaded, event.total || body.size);
    xhr.onload = () =>
      resolve({
        status: xhr.status,
        text: xhr.responseText,
        retryAfter: xhr.getResponseHeader('Retry-After'),
      });
    xhr.onerror = xhr.onabort = xhr.ontimeout = () => reject(new Error('No answer'));
    if (signal.aborted) return reject(new Error('Stopped'));
    signal.addEventListener('abort', () => xhr.abort(), { once: true });
    xhr.send(body);
  });
}
