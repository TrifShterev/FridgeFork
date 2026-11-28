import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { cx } from '../cx';
import styles from './Avatar.module.css';
import { avatarPresetUrl, isAvatarPresetId } from './presets';

export type AvatarKind = 'none' | 'preset' | 'upload';
export type AvatarSize = 'sm' | 'md' | 'lg' | 'xl';

export interface AvatarProps {
  kind: AvatarKind;
  /** Preset id (kind "preset"). An unknown id falls back to the initial. */
  presetId?: string | null;
  /** Image URL (kind "upload"). A URL that fails to load falls back to the initial. */
  url?: string | null;
  /** The person's name: its first letter is the fallback, and it names an uploaded photo. */
  name?: string | null;
  size: AvatarSize;
  /** Overrides the default alt text of a preset or uploaded photo. */
  alt?: string;
  /** Hides the avatar from assistive technology (when the surrounding control already has a name). */
  decorative?: boolean;
  /** Plan badge shown under the avatar, e.g. "PRO" or "PREMIUM". The text is already translated by the caller. */
  planBadge?: string;
  className?: string;
  'data-cy'?: string;
}

/** A round avatar: a food preset, the uploaded photo, or the initial of the name on gold. */
export function Avatar({ planBadge, ...props }: AvatarProps) {
  if (planBadge === undefined || planBadge === '') return <AvatarBase {...props} />;
  return (
    <span className={styles.root}>
      <AvatarBase {...props} />
      {/* A real space between the initial and the badge: the visible text reads "E PRO", not "EPRO". It does not render in a flex box. */}
      {' '}
      <span className={styles.badge} aria-hidden={props.decorative ? 'true' : undefined} data-cy={props['data-cy'] ? `${props['data-cy']}-plan` : undefined}>
        {planBadge}
      </span>
    </span>
  );
}

function AvatarBase({ kind, presetId, url, name, size, alt, decorative = false, className, 'data-cy': dataCy }: AvatarProps) {
  const { t } = useTranslation();
  const [failedUrl, setFailedUrl] = useState<string | null>(null);
  const initial = name?.trim().charAt(0).toUpperCase() ?? '';
  const preset = kind === 'preset' && isAvatarPresetId(presetId) ? presetId : undefined;
  const photoUrl = kind === 'upload' && url && url !== failedUrl ? url : undefined;
  const rootClass = cx(styles.avatar, styles[size], className);

  if (preset !== undefined) {
    return (
      <span className={rootClass} data-kind="preset" data-cy={dataCy}>
        <img
          src={avatarPresetUrl(preset)}
          alt={decorative ? '' : (alt ?? t(`avatar.presets.${preset}`))}
          className={styles.image}
          draggable={false}
        />
      </span>
    );
  }

  if (photoUrl !== undefined) {
    const photoAlt = alt ?? (name?.trim() ? t('avatar.photoOf', { name: name.trim() }) : t('avatar.photo'));
    return (
      <span className={rootClass} data-kind="upload" data-cy={dataCy}>
        <img
          src={photoUrl}
          alt={decorative ? '' : photoAlt}
          className={styles.image}
          draggable={false}
          onError={() => {
            setFailedUrl(photoUrl);
          }}
        />
      </span>
    );
  }

  return (
    <span className={cx(rootClass, styles.initial)} data-kind="none" data-cy={dataCy}>
      <span aria-hidden="true">{initial}</span>
    </span>
  );
}
