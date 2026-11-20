import { useEffect, useId, useState, type ChangeEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '../Button/Button';
import { buttonClasses } from '../Button/buttonClasses';
import { cx } from '../cx';
import { IMAGE_ACCEPT, IMAGE_MAX_BYTES, validateImageFile, type ImagePickerError } from './imageFile';
import styles from './ImagePicker.module.css';

export interface ImagePickerProps {
  /** Visible label of the chooser button, e.g. "Upload your photo". */
  label: string;
  /** The chosen file (controlled). Pass null to clear, e.g. after a successful upload. */
  file: File | null;
  /** Called with the new file, or null when it is removed. Invalid files are rejected and never reported here. */
  onChange: (file: File | null) => void;
  /** Called when a file is rejected, so the parent can track the error too. */
  onReject?: (reason: ImagePickerError) => void;
  /** Image already stored on the server, shown as the preview until a new file is chosen. */
  currentUrl?: string;
  /** Help text under the picker. */
  hint?: string;
  /** Alt text of the preview. Defaults to the avatar text. */
  previewAlt?: string;
  /** Label of the Remove button. Defaults to the avatar text. */
  removeLabel?: string;
  maxBytes?: number;
  disabled?: boolean;
  className?: string;
  /** Selector for the native file input; error `${data-cy}-error`, preview `${data-cy}-preview`, remove `${data-cy}-remove`. */
  'data-cy'?: string;
}

/**
 * A styled file input for a single image. It checks the type (JPEG, PNG, WebP) and the size (5 MB) before
 * anything is sent, previews the file with an object URL (revoked on change and unmount), and offers Remove.
 */
export function ImagePicker({
  label,
  file,
  onChange,
  onReject,
  currentUrl,
  hint,
  previewAlt,
  removeLabel,
  maxBytes = IMAGE_MAX_BYTES,
  disabled = false,
  className,
  'data-cy': dataCy,
}: ImagePickerProps) {
  const { t } = useTranslation();
  const inputId = useId();
  const hintId = hint ? `${inputId}-hint` : undefined;
  const errorId = `${inputId}-error`;
  const [error, setError] = useState<ImagePickerError | null>(null);
  const [preview, setPreview] = useState<string | null>(null);
  const sel = (suffix: string) => (dataCy ? `${dataCy}-${suffix}` : undefined);

  useEffect(() => {
    if (!file) return;
    const url = URL.createObjectURL(file);
    // eslint-disable-next-line react-hooks/set-state-in-effect -- syncs state with a browser resource (object URL) that must be created and revoked in an effect
    setPreview(url);
    return () => {
      URL.revokeObjectURL(url);
      setPreview(null);
    };
  }, [file]);

  const shownUrl = file ? preview : (currentUrl ?? null);
  const describedBy = cx(hintId, error ? errorId : undefined) || undefined;

  const choose = (event: ChangeEvent<HTMLInputElement>) => {
    const chosen = event.target.files?.[0];
    // Reset so choosing the same file again (after Remove) still fires a change event.
    event.target.value = '';
    if (!chosen) return;
    const problem = validateImageFile(chosen, maxBytes);
    setError(problem);
    if (problem) {
      onReject?.(problem);
      return;
    }
    onChange(chosen);
  };

  return (
    <div className={cx(styles.root, className)}>
      <div className={styles.row}>
        {shownUrl ? (
          <img src={shownUrl} alt={previewAlt ?? t('avatar.previewAlt')} className={styles.preview} data-cy={sel('preview')} />
        ) : (
          <span className={styles.placeholder} aria-hidden="true" />
        )}
        <div className={styles.actions}>
          <label className={cx(styles.trigger, disabled && styles.disabled)}>
            <input
              id={inputId}
              type="file"
              accept={IMAGE_ACCEPT}
              className={styles.input}
              disabled={disabled}
              aria-describedby={describedBy}
              aria-invalid={error ? true : undefined}
              onChange={choose}
              data-cy={dataCy}
            />
            {/* A file input needs a <label>, so the trigger wears the shared button look instead of being a <button>. */}
            <span className={buttonClasses({ variant: 'secondary', size: 'md' }, styles.button)}>{label}</span>
          </label>
          {file ? (
            <Button
              variant="ghost"
              size="sm"
              disabled={disabled}
              onClick={() => {
                setError(null);
                onChange(null);
              }}
              data-cy={sel('remove')}
            >
              {removeLabel ?? t('avatar.remove')}
            </Button>
          ) : null}
        </div>
      </div>
      {hint ? (
        <span id={hintId} className={styles.hint}>
          {hint}
        </span>
      ) : null}
      {error ? (
        <span id={errorId} className={styles.error} role="alert" data-cy={sel('error')}>
          {error === 'type' ? t('avatar.errors.type') : t('avatar.errors.size', { max: Math.round(maxBytes / (1024 * 1024)) })}
        </span>
      ) : null}
    </div>
  );
}
