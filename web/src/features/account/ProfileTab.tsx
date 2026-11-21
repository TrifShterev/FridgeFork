import { useQueryClient } from '@tanstack/react-query';
import { useMemo, useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import {
  getGetCurrentUserQueryKey,
  getGetMyProfileQueryKey,
  useGetMyProfile,
  useRemoveMyAvatar,
  useSetMyAvatarPreset,
  useUpdateMyProfile,
  useUploadMyAvatar,
} from '../../api/generated/endpoints/me/me';
import { AvatarKind } from '../../api/generated/model/avatarKind';
import type { CurrentUserDto } from '../../api/generated/model/currentUserDto';
import type { ProfileDto } from '../../api/generated/model/profileDto';
import { isApiError } from '../../api/problem';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { Avatar } from '../../ui/Avatar/Avatar';
import { AvatarPresetPicker } from '../../ui/Avatar/AvatarPresetPicker';
import { isAvatarPresetId, type AvatarPresetId } from '../../ui/Avatar/presets';
import { Button } from '../../ui/Button/Button';
import { ImagePicker } from '../../ui/ImagePicker/ImagePicker';
import { Input } from '../../ui/Input/Input';
import { Select } from '../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { useToast } from '../../ui/Toast/toastContext';
import { countryOptions } from '../auth/signup/countries';
import { describeSignUpFailure } from '../auth/signup/signupErrors';
import { blankToNull, emptyDraft, validateStep, type SignUpFieldErrors } from '../auth/signup/signupModel';
import { describeAvatarFailure, describeProfileFailure } from './accountErrors';
import styles from './Account.module.css';
import { useFocusFirstError } from '../../lib/useFocusFirstError';

export interface ProfileTabProps {
  user: CurrentUserDto;
}

/** Profile tab: name, phone and address, and the avatar (a food preset or an uploaded photo). */
export function ProfileTab({ user }: ProfileTabProps) {
  const { t } = useTranslation();
  const profile = useGetMyProfile();

  return (
    <div className={styles.tab} data-cy="account-profile">
      {profile.isPending ? (
        <SkeletonGroup label={t('common.loading')} className={styles.skeleton} data-cy="account-profile-loading">
          <Skeleton shape="block" />
          <Skeleton shape="block" />
        </SkeletonGroup>
      ) : profile.isError ? (
        <QueryErrorView
          error={profile.error}
          onRetry={() => {
            void profile.refetch();
          }}
        />
      ) : (
        <ProfileForm profile={profile.data} />
      )}
      <AvatarSection user={user} />
    </div>
  );
}

function ProfileForm({ profile }: { profile: ProfileDto }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const queryClient = useQueryClient();
  const toast = useToast();
  const update = useUpdateMyProfile();
  const countries = useMemo(() => countryOptions(lang, t('auth.signup.fields.countryPlaceholder')), [lang, t]);
  const [displayName, setDisplayName] = useState(profile.displayName ?? '');
  const [phone, setPhone] = useState(profile.phone ?? '');
  const [addressLine, setAddressLine] = useState(profile.addressLine ?? '');
  const [city, setCity] = useState(profile.city ?? '');
  const [postCode, setPostCode] = useState(profile.postCode ?? '');
  const [countryCode, setCountryCode] = useState(profile.countryCode ?? '');
  const [errors, setErrors] = useState<SignUpFieldErrors>({});
  const [formError, setFormError] = useState<string | null>(null);
  const { ref: errorRef, request: requestErrorFocus } = useFocusFirstError();

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    setFormError(null);
    const problems = validateStep('profile', { ...emptyDraft(), displayName, phone }, true);
    const local: SignUpFieldErrors = {};
    if (problems.displayName) local.displayName = t('auth.signup.errors.nameRequired');
    if (problems.phone) local.phone = t(`auth.signup.errors.${problems.phone}`);
    setErrors(local);
    if (Object.keys(local).length > 0) {
      requestErrorFocus();
      return;
    }
    update.mutate(
      {
        data: {
          displayName: displayName.trim(),
          phone: phone.trim(),
          addressLine: blankToNull(addressLine),
          city: blankToNull(city),
          postCode: blankToNull(postCode),
          countryCode: blankToNull(countryCode),
        },
      },
      {
        onSuccess: (saved) => {
          queryClient.setQueryData(getGetMyProfileQueryKey(), saved);
          void queryClient.invalidateQueries({ queryKey: getGetCurrentUserQueryKey() });
          toast.show({ message: t('account.profile.saved'), tone: 'success', 'data-cy': 'account-profile-saved-toast' });
        },
        onError: (failure) => {
          const fields = isApiError(failure) && failure.kind === 'validation' ? describeSignUpFailure(t, failure).fields : undefined;
          if (fields && Object.keys(fields).length > 0) setErrors(fields);
          else setFormError(describeProfileFailure(t, failure));
          requestErrorFocus();
        },
      },
    );
  };

  return (
    <form ref={errorRef} className={styles.card} onSubmit={submit} noValidate data-cy="account-profile-form">
      <h2 className={styles.h2}>{t('account.profile.title')}</h2>
      <Input
        label={t('account.profile.email')}
        hint={t('account.profile.emailNote')}
        type="email"
        value={profile.email}
        readOnly
        data-cy="account-email"
      />
      <Input
        label={t('auth.signup.fields.name')}
        value={displayName}
        onChange={(event) => {
          setDisplayName(event.target.value);
        }}
        autoComplete="name"
        maxLength={80}
        required
        error={errors.displayName}
        data-cy="account-name"
      />
      <Input
        label={t('auth.signup.fields.phone')}
        hint={t('auth.signup.fields.phoneHint')}
        type="tel"
        value={phone}
        onChange={(event) => {
          setPhone(event.target.value);
        }}
        autoComplete="tel"
        maxLength={20}
        required
        error={errors.phone}
        data-cy="account-phone"
      />
      <Input
        label={t('auth.signup.fields.address')}
        value={addressLine}
        onChange={(event) => {
          setAddressLine(event.target.value);
        }}
        autoComplete="street-address"
        maxLength={200}
        error={errors.addressLine}
        data-cy="account-address"
      />
      <div className={styles.row}>
        <Input
          label={t('auth.signup.fields.city')}
          value={city}
          onChange={(event) => {
            setCity(event.target.value);
          }}
          autoComplete="address-level2"
          maxLength={100}
          error={errors.city}
          data-cy="account-city"
        />
        <Input
          label={t('auth.signup.fields.postcode')}
          value={postCode}
          onChange={(event) => {
            setPostCode(event.target.value);
          }}
          autoComplete="postal-code"
          maxLength={20}
          error={errors.postCode}
          data-cy="account-postcode"
        />
      </div>
      <Select
        label={t('auth.signup.fields.country')}
        options={countries}
        value={countryCode}
        onChange={(event) => {
          setCountryCode(event.target.value);
        }}
        autoComplete="country"
        data-cy="account-country"
      />
      {formError ? (
        <p className={styles.formError} role="alert" data-cy="account-profile-error">
          {formError}
        </p>
      ) : null}
      <div className={styles.actions}>
        <Button type="submit" variant="primary" size="lg" loading={update.isPending} data-cy="account-profile-save">
          {t('account.profile.save')}
        </Button>
      </div>
    </form>
  );
}

function AvatarSection({ user }: { user: CurrentUserDto }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const toast = useToast();
  const setPreset = useSetMyAvatarPreset();
  const upload = useUploadMyAvatar();
  const remove = useRemoveMyAvatar();
  const [file, setFile] = useState<File | null>(null);
  const [error, setError] = useState<string | null>(null);
  const busy = setPreset.isPending || upload.isPending || remove.isPending;
  const selectedPreset: AvatarPresetId | null = user.avatar.kind === AvatarKind.preset && isAvatarPresetId(user.avatar.presetId) ? user.avatar.presetId : null;

  const applied = (updated: CurrentUserDto, message: string) => {
    queryClient.setQueryData(getGetCurrentUserQueryKey(), updated);
    setError(null);
    toast.show({ message, tone: 'success', 'data-cy': 'account-avatar-toast' });
  };
  const failed = (failure: unknown) => {
    setError(describeAvatarFailure(t, failure));
  };

  return (
    <section className={styles.card} aria-labelledby="account-avatar-title" data-cy="account-avatar-section">
      <h2 id="account-avatar-title" className={styles.h2}>
        {t('account.profile.avatarTitle')}
      </h2>
      <div className={styles.avatarRow}>
        <Avatar
          kind={user.avatar.kind}
          presetId={user.avatar.presetId}
          url={user.avatar.url}
          name={user.displayName ?? user.email}
          size="xl"
          data-cy="account-avatar-current"
        />
        <p className={styles.muted}>{t('account.profile.avatarLead')}</p>
      </div>
      <AvatarPresetPicker
        name="account-avatar-preset"
        value={selectedPreset}
        disabled={busy}
        onChange={(presetId) => {
          setFile(null);
          setPreset.mutate(
            { data: { presetId } },
            {
              onSuccess: (updated) => {
                applied(updated, t('account.profile.avatarSaved'));
              },
              onError: failed,
            },
          );
        }}
        data-cy="account-avatar"
      />
      <p className={styles.muted}>{t('avatar.or')}</p>
      <ImagePicker
        label={t('avatar.upload')}
        hint={t('avatar.hint')}
        file={file}
        disabled={busy}
        onChange={(chosen) => {
          setFile(chosen);
          setError(null);
        }}
        data-cy="account-avatar-upload"
      />
      {error ? (
        <p className={styles.formError} role="alert" data-cy="account-avatar-error">
          {error}
        </p>
      ) : null}
      <div className={styles.actions}>
        {file ? (
          <Button
            variant="primary"
            size="md"
            loading={upload.isPending}
            onClick={() => {
              upload.mutate(
                { data: { file } },
                {
                  onSuccess: (updated) => {
                    setFile(null);
                    applied(updated, t('account.profile.avatarSaved'));
                  },
                  onError: failed,
                },
              );
            }}
            data-cy="account-avatar-upload-save"
          >
            {t('account.profile.useUpload')}
          </Button>
        ) : null}
        {user.avatar.kind !== AvatarKind.none ? (
          <Button
            variant="outline"
            size="md"
            loading={remove.isPending}
            onClick={() => {
              remove.mutate(undefined, {
                onSuccess: (updated) => {
                  applied(updated, t('account.profile.avatarRemoved'));
                },
                onError: failed,
              });
            }}
            data-cy="account-avatar-remove"
          >
            {t('account.profile.remove')}
          </Button>
        ) : null}
      </div>
    </section>
  );
}
