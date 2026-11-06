import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { AvatarPresetPicker } from '../../../ui/Avatar/AvatarPresetPicker';
import { ImagePicker } from '../../../ui/ImagePicker/ImagePicker';
import { Input } from '../../../ui/Input/Input';
import { Select } from '../../../ui/Select/Select';
import { useLanguage } from '../../../i18n/useLanguage';
import { countryOptions } from './countries';
import type { SignUpDraft, SignUpFieldErrors } from './signupModel';
import authStyles from '../Auth.module.css';
import signup from './SignUp.module.css';

export interface ProfileStepProps {
  draft: SignUpDraft;
  onChange: (patch: Partial<SignUpDraft>) => void;
  errors: SignUpFieldErrors;
}

/** Step 2: name, phone and country (required), optional address, and an avatar (a preset or an uploaded photo). */
export function ProfileStep({ draft, onChange, errors }: ProfileStepProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const countries = useMemo(() => countryOptions(lang, t('auth.signup.fields.countryPlaceholder')), [lang, t]);

  return (
    <>
      <Input
        label={t('auth.signup.fields.name')}
        hint={t('auth.signup.fields.nameHint')}
        value={draft.displayName}
        onChange={(event) => {
          onChange({ displayName: event.target.value });
        }}
        autoComplete="name"
        maxLength={100}
        required
        error={errors.displayName}
        data-cy="signup-name"
      />
      <Input
        label={t('auth.signup.fields.phone')}
        hint={t('auth.signup.fields.phoneHint')}
        type="tel"
        value={draft.phone}
        onChange={(event) => {
          onChange({ phone: event.target.value });
        }}
        autoComplete="tel"
        maxLength={20}
        required
        error={errors.phone}
        data-cy="signup-phone"
      />
      <Input
        label={t('auth.signup.fields.address')}
        value={draft.addressLine}
        onChange={(event) => {
          onChange({ addressLine: event.target.value });
        }}
        autoComplete="street-address"
        maxLength={200}
        error={errors.addressLine}
        data-cy="signup-address"
      />
      <div className={signup.row}>
        <Input
          label={t('auth.signup.fields.city')}
          value={draft.city}
          onChange={(event) => {
            onChange({ city: event.target.value });
          }}
          autoComplete="address-level2"
          maxLength={100}
          error={errors.city}
          data-cy="signup-city"
        />
        <Input
          label={t('auth.signup.fields.postcode')}
          value={draft.postCode}
          onChange={(event) => {
            onChange({ postCode: event.target.value });
          }}
          autoComplete="postal-code"
          maxLength={20}
          error={errors.postCode}
          data-cy="signup-postcode"
        />
      </div>
      <Select
        label={t('auth.signup.fields.country')}
        options={countries}
        value={draft.countryCode}
        onChange={(event) => {
          onChange({ countryCode: event.target.value });
        }}
        autoComplete="country"
        required
        error={errors.countryCode}
        data-cy="signup-country"
      />

      <div className={signup.avatarBlock} data-cy="signup-avatar-section">
        <h3 className={signup.subtitle}>{t('auth.signup.avatarTitle')}</h3>
        <p className={signup.muted}>{t('auth.signup.avatarLead')}</p>
        <AvatarPresetPicker
          name="signup-avatar-preset"
          value={draft.avatarPresetId}
          onChange={(id) => {
            // A preset and an uploaded photo exclude each other.
            onChange({ avatarPresetId: id, avatarFile: null });
          }}
          data-cy="signup-avatar"
        />
        <p className={authStyles.divider}>
          <span>{t('avatar.or')}</span>
        </p>
        <ImagePicker
          label={t('avatar.upload')}
          hint={t('avatar.hint')}
          file={draft.avatarFile}
          onChange={(file) => {
            onChange({ avatarFile: file, avatarPresetId: file ? null : draft.avatarPresetId });
          }}
          data-cy="signup-avatar-upload"
        />
        {errors.avatar ? (
          <span className={signup.error} role="alert" data-cy="signup-avatar-error">
            {errors.avatar}
          </span>
        ) : null}
      </div>
    </>
  );
}
