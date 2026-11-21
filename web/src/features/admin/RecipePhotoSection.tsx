import { useQueryClient } from '@tanstack/react-query';
import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import {
  getGetAdminRecipeQueryKey,
  useRemoveAdminRecipePhoto,
  useUploadAdminRecipePhoto,
} from '../../api/generated/endpoints/admin/admin';
import type { AdminRecipeResponse } from '../../api/generated/model/adminRecipeResponse';
import { mediaUrl } from '../../api/http';
import { isApiError } from '../../api/problem';
import { Button } from '../../ui/Button/Button';
import { IMAGE_MAX_BYTES } from '../../ui/ImagePicker/imageFile';
import { ImagePicker } from '../../ui/ImagePicker/ImagePicker';
import { Input } from '../../ui/Input/Input';
import { Modal } from '../../ui/Modal/Modal';
import { PlaceholderPhoto } from '../../ui/PlaceholderPhoto/PlaceholderPhoto';
import { Tag } from '../../ui/Tag/Tag';
import { describeAdminError } from './adminErrors';
import styles from './RecipePhotoSection.module.css';

const CREDIT_MAX = 50;
const CREDIT_URL_MAX = 400;
// Admin lists plus the public recipe and suggestion queries, so the new photo shows up everywhere.
const REFRESH_PREFIXES = ['/api/v1/admin/', '/api/v1/recipes', '/api/v1/suggestions'];

interface Message {
  tone: 'success' | 'error';
  text: string;
}

export interface RecipePhotoSectionProps {
  recipe: AdminRecipeResponse;
  /** Called with the saved recipe after an upload or removal, so the page can keep the unsaved text edits. */
  onSaved?: (saved: AdminRecipeResponse) => void;
}

function isHttpsUrl(value: string): boolean {
  try {
    return new URL(value).protocol === 'https:';
  } catch {
    return false;
  }
}

/** Upload, replace or remove the recipe photo, with an optional credit. Edit page only. */
export function RecipePhotoSection({ recipe, onSaved }: RecipePhotoSectionProps) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const etagHeader = { request: { headers: { 'If-Match': recipe.etag } } };
  const upload = useUploadAdminRecipePhoto(etagHeader);
  const remove = useRemoveAdminRecipePhoto(etagHeader);
  const [file, setFile] = useState<File | null>(null);
  const [credit, setCredit] = useState(recipe.imageCredit ?? '');
  const [creditUrl, setCreditUrl] = useState(recipe.imageCreditUrl ?? '');
  const [attempted, setAttempted] = useState(false);
  const [message, setMessage] = useState<Message | null>(null);
  const [confirmRemove, setConfirmRemove] = useState(false);
  const cancelRef = useRef<HTMLButtonElement>(null);

  const hasPhoto = recipe.imageUrl != null;
  const busy = upload.isPending || remove.isPending;
  const deleted = recipe.deletedAt != null;
  const creditTrim = credit.trim();
  const urlTrim = creditUrl.trim();

  let creditError: string | undefined;
  if (creditTrim.length > CREDIT_MAX) creditError = t('admin.photo.errors.creditLong');
  let urlError: string | undefined;
  if (urlTrim.length > CREDIT_URL_MAX) urlError = t('admin.photo.errors.creditUrlLong');
  else if (urlTrim && !isHttpsUrl(urlTrim)) urlError = t('admin.photo.errors.creditUrlInvalid');
  else if (urlTrim && !creditTrim) urlError = t('admin.photo.errors.creditUrlNeedsCredit');

  const afterSave = (saved: AdminRecipeResponse, text: string) => {
    queryClient.setQueryData(getGetAdminRecipeQueryKey(saved.id), saved);
    onSaved?.(saved);
    void queryClient.invalidateQueries({
      predicate: (query) => {
        const head = query.queryKey[0];
        return typeof head === 'string' && REFRESH_PREFIXES.some((prefix) => head.startsWith(prefix));
      },
    });
    setFile(null);
    setAttempted(false);
    setCredit(saved.imageCredit ?? '');
    setCreditUrl(saved.imageCreditUrl ?? '');
    setMessage({ tone: 'success', text });
  };

  const onFailure = (failure: unknown) => {
    if (isApiError(failure) && (failure.status === 412 || failure.status === 409)) {
      void queryClient.invalidateQueries({ queryKey: getGetAdminRecipeQueryKey(recipe.id) });
    }
    if (isApiError(failure) && failure.status === 412) {
      setMessage({ tone: 'error', text: t('admin.form.staleRedo') });
      return;
    }
    setMessage({ tone: 'error', text: describeAdminError(t, failure) });
  };

  const runUpload = () => {
    if (!file || busy || deleted) return;
    setAttempted(true);
    if (creditError || urlError) return;
    setMessage(null);
    // creditUrl is never sent without credit; blank fields are left out.
    const data = {
      file,
      ...(creditTrim ? { credit: creditTrim } : {}),
      ...(creditTrim && urlTrim ? { creditUrl: urlTrim } : {}),
    };
    upload.mutate(
      { id: recipe.id, data },
      {
        onSuccess: (saved) => {
          afterSave(saved, t('admin.photo.uploaded'));
        },
        onError: onFailure,
      },
    );
  };

  const runRemove = () => {
    setMessage(null);
    remove.mutate(
      { id: recipe.id },
      {
        onSuccess: (saved) => {
          setConfirmRemove(false);
          afterSave(saved, t('admin.photo.removed'));
        },
        onError: (failure) => {
          setConfirmRemove(false);
          onFailure(failure);
        },
      },
    );
  };

  const src = mediaUrl(recipe.imageUrl);
  const showCredit = recipe.imageCredit != null && recipe.imageCredit !== '';
  const safeCreditUrl = recipe.imageCreditUrl != null && isHttpsUrl(recipe.imageCreditUrl) ? recipe.imageCreditUrl : null;

  return (
    <section className={styles.section} aria-labelledby="admin-photo-title" data-cy="admin-photo">
      <h2 id="admin-photo-title" className={styles.title}>
        {t('admin.photo.title')}
      </h2>
      <div className={styles.current}>
        {src ? (
          <img src={src} alt={t('admin.photo.currentAlt')} className={styles.photo} data-cy="admin-photo-current" />
        ) : (
          <PlaceholderPhoto course={recipe.course} seed={recipe.id} className={styles.photo} data-cy="admin-photo-placeholder" />
        )}
        <div className={styles.meta}>
          {hasPhoto ? (
            <Tag tone="neutral" data-cy="admin-photo-source">
              {recipe.imageSource === 'uploaded' ? t('admin.photo.sourceUploaded') : t('admin.photo.sourceStock')}
            </Tag>
          ) : (
            <p className={styles.muted}>{t('admin.photo.none')}</p>
          )}
          {showCredit ? (
            <p className={styles.muted} data-cy="admin-photo-credit-shown">
              {safeCreditUrl ? (
                <a href={safeCreditUrl} target="_blank" rel="noopener noreferrer nofollow ugc" className={styles.link}>
                  {t('admin.photo.creditShown', { credit: recipe.imageCredit })}
                </a>
              ) : (
                t('admin.photo.creditShown', { credit: recipe.imageCredit })
              )}
            </p>
          ) : null}
        </div>
      </div>

      {message ? (
        <p
          className={message.tone === 'error' ? styles.error : styles.success}
          role={message.tone === 'error' ? 'alert' : 'status'}
          data-cy="admin-photo-message"
        >
          {message.text}
        </p>
      ) : null}

      <ImagePicker
        label={t('admin.photo.chooseLabel')}
        hint={t('admin.photo.chooseHint')}
        previewAlt={t('admin.photo.previewAlt')}
        removeLabel={t('admin.photo.clearFile')}
        file={file}
        maxBytes={IMAGE_MAX_BYTES}
        disabled={busy || deleted}
        onChange={(chosen) => {
          setFile(chosen);
          setMessage(null);
        }}
        data-cy="admin-photo-picker"
      />
      <div className={styles.fields}>
        <Input
          label={t('admin.photo.creditLabel')}
          hint={t('admin.photo.creditHint')}
          value={credit}
          disabled={busy || deleted}
          error={attempted ? creditError : undefined}
          onChange={(event) => {
            setCredit(event.target.value);
          }}
          data-cy="admin-photo-credit"
        />
        <Input
          label={t('admin.photo.creditUrlLabel')}
          hint={t('admin.photo.creditUrlHint')}
          type="url"
          inputMode="url"
          value={creditUrl}
          disabled={busy || deleted}
          error={attempted ? urlError : undefined}
          onChange={(event) => {
            setCreditUrl(event.target.value);
          }}
          data-cy="admin-photo-credit-url"
        />
      </div>
      <div className={styles.actions}>
        <Button size="lg" loading={upload.isPending} disabled={!file || busy || deleted} onClick={runUpload} data-cy="admin-photo-upload">
          {hasPhoto ? t('admin.photo.replace') : t('admin.photo.upload')}
        </Button>
        {hasPhoto ? (
          <Button
            variant="danger"
            size="lg"
            disabled={busy || deleted}
            onClick={() => {
              setConfirmRemove(true);
            }}
            data-cy="admin-photo-remove"
          >
            {t('admin.photo.remove')}
          </Button>
        ) : null}
      </div>
      {hasPhoto ? <p className={styles.muted}>{t('admin.photo.removeHint')}</p> : null}

      <Modal
        open={confirmRemove}
        onClose={() => {
          setConfirmRemove(false);
        }}
        title={t('admin.photo.removeTitle')}
        description={t('admin.photo.removeBody')}
        initialFocusRef={cancelRef}
        data-cy="admin-photo-remove-dialog"
      >
        <div className={styles.actions}>
          <Button variant="danger" size="lg" loading={remove.isPending} onClick={runRemove} data-cy="admin-photo-remove-confirm">
            {t('admin.photo.removeConfirm')}
          </Button>
          <Button
            ref={cancelRef}
            variant="ghost"
            size="lg"
            onClick={() => {
              setConfirmRemove(false);
            }}
            data-cy="admin-photo-remove-cancel"
          >
            {t('admin.bulk.cancel')}
          </Button>
        </div>
      </Modal>
    </section>
  );
}
