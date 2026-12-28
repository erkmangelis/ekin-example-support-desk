import { download } from '../lib/api';
import { bytes, when } from '../lib/format';
import type { Message } from '../lib/types';

/** The messages of a ticket, oldest first. Internal notes get their own colour so nobody mistakes them for replies. */
export function Conversation({ messages, filePath }: { messages: Message[]; filePath: (fileId: string) => string }) {
  return (
    <ol className="conversation">
      {messages.map((message) => (
        <li key={message.id} className={`bubble ${message.author}${message.internal ? ' internal' : ''}`}>
          <div className="bubble-head">
            <strong>{message.authorName}</strong>
            {message.internal && <span className="badge warn">Internal note</span>}
            <span className="faint small">{when(message.createdAt)}</span>
          </div>
          <div className="bubble-body">{message.body}</div>
          {message.attachments.length > 0 && (
            <ul className="files">
              {message.attachments.map((file) => (
                <li key={file.id}>
                  <button type="button" className="file-chip" onClick={() => void download(filePath(file.id), file.fileName)}>
                    {file.fileName} <span className="faint">{bytes(file.size)}</span>
                  </button>
                </li>
              ))}
            </ul>
          )}
        </li>
      ))}
    </ol>
  );
}

/** A file input that lists what was picked, with the desk's limit on how many. */
export function FilePicker({ files, onChange, max }: { files: File[]; onChange: (files: File[]) => void; max: number }) {
  return (
    <div className="file-picker">
      <label className="btn small">
        Attach files
        <input
          type="file"
          multiple
          hidden
          onChange={(event) => {
            onChange([...files, ...Array.from(event.target.files ?? [])].slice(0, max));
            event.target.value = '';
          }}
        />
      </label>
      {files.map((file, index) => (
        <span key={`${file.name}-${index}`} className="file-chip">
          {file.name} <span className="faint">{bytes(file.size)}</span>
          <button type="button" className="link-btn" aria-label={`Remove ${file.name}`} onClick={() => onChange(files.filter((_, i) => i !== index))}>×</button>
        </span>
      ))}
      <span className="faint small">Up to {max} files</span>
    </div>
  );
}
