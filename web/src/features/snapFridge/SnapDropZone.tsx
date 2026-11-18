import { useId, useState, type ChangeEvent, type DragEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { cx } from '../../ui/cx';
import { CameraIcon } from '../../ui/Icon/icons';
import { IMAGE_ACCEPT, validateImageFile, type ImagePickerError } from '../../ui/ImagePicker/imageFile';
import styles from './SnapCapture.module.css';

/** A phone photo is far bigger than the API's 5 MB limit; it is resized to about 1,600 px before it is sent. */
export const SNAP_INPUT_MAX_BYTES = 30 * 1024 * 1024;

export interface SnapDropZoneProps {
  /** A valid image was chosen, dropped or taken. */
  onFile: (file: File) => void;
  disabled?: boolean;
}

/**
 * Where the photo comes from: drag and drop, "Take a photo" (the camera on a phone) or "Choose a photo" (the
 * gallery or files). Type and size are checked here; the server checks again.
 */
export function SnapDropZone({ onFile, disabled = false }: SnapDropZoneProps) {
  const { t } = useTranslation();
  const errorId = useId();
  const [dragging, setDragging] = useState(false);
  const [error, setError] = useState<ImagePickerError | null>(null);

  const accept = (file: File | undefined) => {
    if (!file) return;
    const problem = validateImageFile(file, SNAP_INPUT_MAX_BYTES);
    setError(problem);
    if (problem === null) onFile(file);
  };

  const choose = (event: ChangeEvent<HTMLInputElement>) => {
    const chosen = event.target.files?.[0];
    // Reset so choosing the same photo again still fires a change event.
    event.target.value = '';
    accept(chosen);
  };

  const over = (event: DragEvent<HTMLDivElement>) => {
    if (disabled) return;
    event.preventDefault();
    setDragging(true);
  };

  const drop = (event: DragEvent<HTMLDivElement>) => {
    event.preventDefault();
    setDragging(false);
    if (!disabled) accept(event.dataTransfer.files[0]);
  };

  return (
    <div className={styles.dropWrap}>
      <div
        className={cx(styles.drop, dragging && styles.dropActive, disabled && styles.dropDisabled)}
        onDragEnter={over}
        onDragOver={over}
        onDragLeave={() => {
          setDragging(false);
        }}
        onDrop={drop}
        data-cy="snap-drop-zone"
        data-dragging={dragging ? 'true' : 'false'}
      >
        <span className={styles.dropIcon} aria-hidden="true">
          <CameraIcon size={28} />
        </span>
        <p className={styles.dropText}>
          <span className={styles.dragHint}>{t('snap.drop.drag')} </span>
          {t('snap.drop.or')}
        </p>
        <div className={styles.dropActions}>
          <label className={cx(styles.pick, styles.pickPrimary, disabled && styles.pickDisabled)}>
            {/* capture="environment" opens the rear camera on a phone; desktop browsers show the file chooser. */}
            <input
              type="file"
              accept={IMAGE_ACCEPT}
              capture="environment"
              className={styles.fileInput}
              disabled={disabled}
              aria-describedby={error ? errorId : undefined}
              onChange={choose}
              data-cy="snap-file-input"
            />
            <span className={styles.pickFace}>{t('snap.drop.take')}</span>
          </label>
          <label className={cx(styles.pick, disabled && styles.pickDisabled)}>
            <input
              type="file"
              accept={IMAGE_ACCEPT}
              className={styles.fileInput}
              disabled={disabled}
              aria-describedby={error ? errorId : undefined}
              onChange={choose}
              data-cy="snap-gallery-input"
            />
            <span className={styles.pickFace}>{t('snap.drop.choose')}</span>
          </label>
        </div>
        <p className={styles.dropHint}>{t('snap.drop.formats')}</p>
      </div>
      {error ? (
        <p id={errorId} className={styles.error} role="alert" data-cy="snap-drop-error">
          {error === 'type' ? t('snap.drop.errors.type') : t('snap.drop.errors.size')}
        </p>
      ) : null}
    </div>
  );
}
