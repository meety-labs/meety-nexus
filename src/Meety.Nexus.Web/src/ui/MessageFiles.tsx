import { useState } from 'react';
import {
  AttachmentCard,
  AttachmentList,
  Button,
  FileViewer,
  ImageAttachment,
  VideoAttachment,
  type ViewedFile,
} from '@meety-labs/ui';
import type { Attachment, DraftFile } from '../app';
import { kindOf, viewedAs } from './fileKinds';
import { refusalText, sizeText } from './texts';

/** Gives the address of a file of the conversation; `inline` lets the browser show it. */
export type FileUrl = (attachmentId: string, inline: boolean) => string;

/**
 * The files of a message: pictures and videos as previews, the rest as cards. Pictures, video and
 * sound open in a viewer; every file can be downloaded, and what the browser shows opened in a tab.
 * Lost ones greyed.
 */
export function MessageFiles({ files, url }: { files: readonly Attachment[]; url: FileUrl }) {
  const [shown, setShown] = useState<number | null>(null);
  if (files.length === 0) return null;
  const viewed = files.flatMap((file): (ViewedFile & { id: string })[] => {
    const kind = viewedAs(file);
    return kind
      ? [
          {
            id: file.id,
            key: file.id,
            name: file.name,
            detail: sizeText(file.size),
            kind,
            src: url(file.id, true),
            viewHref: url(file.id, true),
            downloadHref: url(file.id, false),
          },
        ]
      : [];
  });
  const opener = (id: string) => {
    const at = viewed.findIndex((file) => file.id === id);
    return at < 0 ? undefined : () => setShown(at);
  };

  return (
    <>
      <AttachmentList label="Files">
        {files.map((file) => {
          const { id, name, contentType, size, width, height, available } = file;
          const kind = viewedAs(file);
          const media = {
            name,
            src: url(id, true),
            downloadHref: url(id, false),
            detail: sizeText(size),
            lost: !available,
            ...(width !== null && height !== null ? { width, height } : {}),
          };
          const onOpen = opener(id);
          if (kind === 'image') {
            return <ImageAttachment key={id} {...media} {...(onOpen ? { onOpen } : {})} />;
          }
          if (kind === 'video') {
            return <VideoAttachment key={id} {...media} {...(onOpen ? { onOpen } : {})} />;
          }
          return (
            <AttachmentCard
              key={id}
              name={name}
              detail={sizeText(size)}
              kind={kindOf(contentType)}
              state={available ? 'ready' : 'lost'}
              {...(available ? { href: url(id, false) } : {})}
              {...(kind && onOpen ? { onOpen, viewHref: url(id, true) } : {})}
            />
          );
        })}
      </AttachmentList>
      <FileViewer files={viewed} index={shown} onIndex={setShown} onClose={() => setShown(null)} />
    </>
  );
}

/** The files a message keeps while it is edited, each with a button that removes it. */
export function KeptFileList({
  files,
  url,
  onRemove,
}: {
  files: readonly Attachment[];
  url: FileUrl;
  onRemove: (id: string) => void;
}) {
  if (files.length === 0) return null;
  return (
    <AttachmentList label="Files of the message">
      {files.map((file) => {
        const { id, name, contentType, size, available } = file;
        return (
          <AttachmentCard
            key={id}
            name={name}
            detail={sizeText(size)}
            kind={kindOf(contentType)}
            state={available ? 'ready' : 'lost'}
            {...(available && viewedAs(file) === 'image' ? { preview: url(id, true) } : {})}
            onRemove={() => onRemove(id)}
          />
        );
      })}
    </AttachmentList>
  );
}

/** The files chosen for the next message, with their progress and what went wrong. */
export function DraftFileList({
  files,
  onRemove,
  onRetry,
  onLeaveOut,
}: {
  files: readonly DraftFile[];
  onRemove: (key: string) => void;
  /** Tries the refused files again that may succeed now. */
  onRetry: () => void;
  /** Removes the refused files, so that the others can be sent. */
  onLeaveOut: () => void;
}) {
  if (files.length === 0) return null;
  const failed = files.filter(({ refused }) => refused !== null);
  return (
    <>
      <AttachmentList label="Files to send">
        {files.map(({ key, name, size, progress, uploaded, refused, preview }) => (
          <AttachmentCard
            key={key}
            name={name}
            detail={sizeText(size)}
            kind={uploaded ? kindOf(uploaded.contentType) : 'file'}
            state={refused !== null ? 'failed' : uploaded ? 'ready' : 'uploading'}
            progress={progress}
            {...(preview ? { preview } : {})}
            {...(refused !== null ? { problem: refusalText(refused) } : {})}
            onRemove={() => onRemove(key)}
          />
        ))}
      </AttachmentList>
      {failed.length > 0 && (
        <p className="small filesfailed" role="status">
          {failed.length === 1 ? '1 file not uploaded.' : `${failed.length} files not uploaded.`}{' '}
          {failed.some(({ retryable }) => retryable) && <Button onClick={onRetry}>Retry</Button>}{' '}
          <Button onClick={onLeaveOut}>Leave out</Button>
        </p>
      )}
    </>
  );
}
