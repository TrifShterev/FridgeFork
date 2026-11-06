import { useTranslation } from 'react-i18next';
import { cx } from '../cx';
import { Avatar } from './Avatar';
import styles from './AvatarPresetPicker.module.css';
import { AVATAR_PRESET_IDS, type AvatarPresetId } from './presets';

export interface AvatarPresetPickerProps {
  /** Selected preset id, or null when none is chosen. */
  value: AvatarPresetId | null;
  onChange: (id: AvatarPresetId) => void;
  /** Group legend. Defaults to the translated "Choose an avatar". */
  legend?: string;
  /** Radio group name; give each picker on one page its own. */
  name?: string;
  disabled?: boolean;
  className?: string;
  /** Prefix: each preset gets `${data-cy}-preset-<id>` (e.g. "signup-avatar-preset-tomato"). */
  'data-cy'?: string;
}

/** The 12 food avatars as a native radio group: arrow keys move, Space picks, the choice has a visible ring. */
export function AvatarPresetPicker({
  value,
  onChange,
  legend,
  name = 'avatar-preset',
  disabled = false,
  className,
  'data-cy': dataCy,
}: AvatarPresetPickerProps) {
  const { t } = useTranslation();

  return (
    <fieldset className={cx(styles.group, className)} disabled={disabled} data-cy={dataCy}>
      <legend className={styles.legend}>{legend ?? t('avatar.choose')}</legend>
      <div className={styles.grid}>
        {AVATAR_PRESET_IDS.map((id) => (
          <label key={id} className={styles.option}>
            <input
              type="radio"
              name={name}
              value={id}
              checked={value === id}
              className={styles.input}
              onChange={() => {
                onChange(id);
              }}
              data-cy={dataCy ? `${dataCy}-preset-${id}` : undefined}
            />
            <span className={styles.face}>
              {/* The radio's accessible name comes from the image alt text (the preset label). */}
              <Avatar kind="preset" presetId={id} size="lg" className={styles.avatar} />
            </span>
          </label>
        ))}
      </div>
    </fieldset>
  );
}
