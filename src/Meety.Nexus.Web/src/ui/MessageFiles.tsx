import { AttachmentCard, AttachmentList, ImageAttachment } from '@meety-labs/ui';
import type { Attachment, DraftFile } from '../app';
import { kindOf, showsInline } from './fileKinds';
import { refusalText, sizeText } from './texts';

/** Gives the address of a file of the conversation; `inline` shows a picture. */
export type FileUrl = (attachmentId: string, inline: boolean) => string;

/** The files of a message: pictures shown, other files as cards to download; lost ones greyed. */
export function MessageFiles({ files, url }: { files: readonly Attachment[]; url: FileUrl }) {
  if (files.length === 0) return null;
  return (
    <AttachmentList label="Files">
      {files.map(({ id, name, contentType, size, width, height, available }) =>
        showsInline(contentType) ? (
          <ImageAttachment
            key={id}
            src={url(id, true)}
            href={url(id, false)}
            name={name}
            detail={sizeText(size)}
            lost={!available}
            {...(width !== null && height !== null ? { width, height } : {})}
          />
        ) : (
          <AttachmentCard
            key={id}
            name={name}
            detail={sizeText(size)}
            kind={kindOf(contentType)}
            state={available ? 'ready' : 'lost'}
            {...(available ? { href: url(id, false) } : {})}
          />
        ),
      )}
    </AttachmentList>
  );
}

/** The files chosen for the next message, with their progress and what went wrong. */
export function DraftFileList({
  files,
  onRemove,
}: {
  files: readonly DraftFile[];
  onRemove: (key: string) => void;
}) {
  if (files.length === 0) return null;
  return (
    <AttachmentList label="Files to send">
      {files.map(({ key, name, size, progress, uploaded, refused }) => (
        <AttachmentCard
          key={key}
          name={name}
          detail={sizeText(size)}
          kind={uploaded ? kindOf(uploaded.contentType) : 'file'}
          state={refused !== null ? 'failed' : uploaded ? 'ready' : 'uploading'}
          progress={progress}
          {...(refused !== null ? { problem: refusalText(refused) } : {})}
          onRemove={() => onRemove(key)}
          removeLabel={`Remove ${name}`}
        />
      ))}
    </AttachmentList>
  );
}
