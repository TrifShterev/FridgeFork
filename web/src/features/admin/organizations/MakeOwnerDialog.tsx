import { keepPreviousData, useQueryClient } from '@tanstack/react-query';
import { useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import { useAssignCompanyAdmin, useListUsers } from '../../../api/generated/endpoints/admin/admin';
import type { AdminUserDto } from '../../../api/generated/model/adminUserDto';
import type { BusinessSubscriptionDto } from '../../../api/generated/model/businessSubscriptionDto';
import type { CompanyAdminDto } from '../../../api/generated/model/companyAdminDto';
import type { OrganizationDetailDto } from '../../../api/generated/model/organizationDetailDto';
import { RoleLevel } from '../../../api/generated/model/roleLevel';
import { UserStatusFilter } from '../../../api/generated/model/userStatusFilter';
import { isApiError } from '../../../api/problem';
import { useDebouncedValue } from '../../../lib/useDebouncedValue';
import { Button } from '../../../ui/Button/Button';
import { Input } from '../../../ui/Input/Input';
import { Modal } from '../../../ui/Modal/Modal';
import { ModalCancel } from '../../../ui/Modal/ModalCancel';
import { useModalDirty } from '../../../ui/Modal/modalContext';
import { Select } from '../../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { useToast } from '../../../ui/Toast/toastContext';
import userStyles from '../AdminUsers.module.css';
import { hasRunningSubscription } from './businessState';
import styles from './MakeOwnerDialog.module.css';
import { describeOrganizationError, invalidateOrganizations, parseUserLimit } from './organizationErrors';

/** The largest page the member list can ask for; the search box reaches everyone else. */
const PAGE_SIZE = 100;

export interface MakeOwnerDialogProps {
  open: boolean;
  onClose: () => void;
  organization: OrganizationDetailDto;
  /** Undefined while it is not known: the dialog then describes the subscription conditionally. */
  business: BusinessSubscriptionDto | undefined;
  /** Called after a save; `replaced` is the Owner who became an ordinary user, if any. */
  onDone: (replaced: CompanyAdminDto | null) => void;
}

/** SuperAdmin: make a user of this company an Owner, replacing a present Owner or next to them. */
export function MakeOwnerDialog({ open, onClose, ...rest }: MakeOwnerDialogProps) {
  const { t } = useTranslation();
  return (
    <Modal
      open={open}
      onClose={onClose}
      title={t('admin.organizations.makeOwner.title')}
      description={t('admin.organizations.makeOwner.lead')}
      confirmCloseWhenDirty
      data-cy="admin-org-make-owner-dialog"
    >
      <MakeOwnerForm onClose={onClose} {...rest} />
    </Modal>
  );
}

type Mode = 'replace' | 'add';

function MakeOwnerForm({ organization, business, onClose, onDone }: Omit<MakeOwnerDialogProps, 'open'>) {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const assign = useAssignCompanyAdmin();
  const owners = organization.companyAdmins.filter((owner) => owner.deletedAt === null);
  const [searchText, setSearchText] = useState('');
  const search = useDebouncedValue(searchText, 300).trim();
  const [selected, setSelected] = useState<AdminUserDto | null>(null);
  const [chosenMode, setMode] = useState<Mode>('replace');
  const [replacedId, setReplacedId] = useState<string | null>(null);
  /** Null until the SuperAdmin types: the field then shows the replaced Owner's limit. */
  const [typedLimit, setTypedLimit] = useState<string | null>(null);
  const [errors, setErrors] = useState<{ user?: string; userLimit?: string; form?: string }>({});
  useModalDirty(selected !== null || typedLimit !== null);

  const members = useListUsers(
    {
      organizationId: organization.id,
      status: UserStatusFilter.active,
      page: 1,
      pageSize: PAGE_SIZE,
      ...(search ? { q: search } : {}),
    },
    { query: { placeholderData: keepPreviousData, staleTime: 0 } },
  );
  const choices = members.data?.items.filter((item) => !item.isCompanyAdmin) ?? [];

  const mode: Mode = owners.length === 0 ? 'add' : chosenMode;
  // The holder of the subscription is the one most likely to be replaced.
  const defaultReplaced = owners.find((owner) => owner.userId === business?.ownerUserId) ?? owners[0];
  const replaced = mode === 'replace' ? (owners.find((owner) => owner.userId === replacedId) ?? defaultReplaced ?? null) : null;
  const limitText = typedLimit ?? (replaced ? String(replaced.userLimit) : '');

  // Before anyone is chosen the sentences are their own texts: a placeholder name would break the grammar.
  const name = selected ? (selected.displayName ?? selected.email) : null;
  const effects: { key: string; text: string }[] = [{ key: 'premium', text: name ? t('admin.organizations.makeOwner.effects.premium', { name }) : t('admin.organizations.makeOwner.effects.premiumUnchosen') }];
  if (business === undefined) {
    effects.push({ key: 'subscription', text: t('admin.organizations.makeOwner.effects.subscriptionMaybe') });
  } else if (hasRunningSubscription(business)) {
    const moves = business.ownerUserId == null || business.ownerUserId === replaced?.userId;
    effects.push({
      key: 'subscription',
      text: moves
        ? name
          ? t('admin.organizations.makeOwner.effects.subscriptionMoves', { name })
          : t('admin.organizations.makeOwner.effects.subscriptionMovesUnchosen')
        : t('admin.organizations.makeOwner.effects.subscriptionStays', { email: business.ownerEmail ?? '' }),
    });
  }
  if (replaced) {
    effects.push({ key: 'replaced', text: t('admin.organizations.makeOwner.effects.replaced', { email: replaced.email }) });
  }
  effects.push({
    key: 'signin',
    text: t(replaced ? 'admin.organizations.makeOwner.effects.signInBoth' : 'admin.organizations.makeOwner.effects.signInOne'),
  });

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    const limit = parseUserLimit(limitText);
    const next: typeof errors = {};
    if (!selected) next.user = t('admin.organizations.makeOwner.userRequired');
    if (limit === null) {
      next.userLimit = t(
        limitText.trim() === '' ? 'admin.organizations.admins.userLimit.required' : 'admin.organizations.admins.userLimit.invalid',
      );
    }
    setErrors(next);
    if (!selected || limit === null) return;

    assign.mutate(
      { id: organization.id, userId: selected.id, data: { userLimit: limit, replaceUserId: replaced?.userId ?? null } },
      {
        onSuccess: () => {
          toast.show({
            message: t('admin.organizations.makeOwner.done', { email: selected.email }),
            tone: 'success',
            'data-cy': 'admin-org-make-owner-toast',
          });
          invalidateOrganizations(queryClient);
          onDone(replaced);
        },
        onError: (failure) => {
          if (isApiError(failure) && failure.status === 400 && failure.problem.errors) {
            const fields = Object.keys(failure.problem.errors).map((field) => field.toLowerCase());
            setErrors(
              fields.some((field) => field.includes('userlimit'))
                ? { userLimit: t('admin.organizations.admins.userLimit.invalid') }
                : { form: t('admin.organizations.makeOwner.replaceInvalid') },
            );
            invalidateOrganizations(queryClient);
          } else if (isApiError(failure) && failure.status === 404) {
            setErrors({ form: t('admin.organizations.makeOwner.notMember') });
            invalidateOrganizations(queryClient);
          } else if (isApiError(failure) && failure.problem.code === 'user-deleted') {
            setErrors({ form: t('admin.organizations.makeOwner.userDeleted') });
            invalidateOrganizations(queryClient);
          } else setErrors({ form: describeOrganizationError(t, failure) });
        },
      },
    );
  };

  let list;
  if (members.isPending) {
    list = (
      <SkeletonGroup label={t('common.loading')} data-cy="admin-org-make-owner-loading">
        <Skeleton shape="block" width="full" />
      </SkeletonGroup>
    );
  } else if (members.isError) {
    list = (
      <>
        <p className={userStyles.formError} role="alert" data-cy="admin-org-make-owner-list-error">
          {describeOrganizationError(t, members.error)}
        </p>
        <Button
          variant="outline"
          size="sm"
          onClick={() => {
            void members.refetch();
          }}
          data-cy="admin-org-make-owner-retry"
        >
          {t('errors.retry')}
        </Button>
      </>
    );
  } else if (choices.length === 0) {
    list = (
      <p className={styles.note} role="status" data-cy={search ? 'admin-org-make-owner-no-match' : 'admin-org-make-owner-no-users'}>
        {t(search ? 'admin.organizations.makeOwner.noMatch' : 'admin.organizations.makeOwner.noUsers')}
      </p>
    );
  } else {
    list = (
      <div className={styles.list} data-cy="admin-org-make-owner-list">
        {choices.map((user) => (
          <label key={user.id} className={styles.option} data-cy="admin-org-make-owner-option">
            <input
              type="radio"
              name="admin-org-make-owner-user"
              value={user.id}
              checked={selected?.id === user.id}
              onChange={() => {
                setSelected(user);
                setErrors({});
              }}
              data-cy="admin-org-make-owner-radio"
            />
            <span className={styles.text}>
              <span>{user.displayName ?? t('admin.users.noName')}</span>
              <span className={styles.meta}>
                {user.email}
                {' · '}
                {t(`admin.users.role.${user.roleLevel === RoleLevel.none ? RoleLevel.user : user.roleLevel}`)}
              </span>
            </span>
          </label>
        ))}
      </div>
    );
  }

  return (
    <form className={userStyles.form} onSubmit={submit} noValidate data-cy="admin-org-make-owner-form">
      <Input
        label={t('admin.organizations.makeOwner.search')}
        type="search"
        value={searchText}
        onChange={(event) => {
          setSearchText(event.target.value);
        }}
        onKeyDown={(event) => {
          if (event.key === 'Enter') event.preventDefault(); // searching is live; Enter must not save
        }}
        autoComplete="off"
        maxLength={100}
        data-cy="admin-org-make-owner-search"
      />
      <fieldset className={styles.group} aria-describedby={errors.user ? 'admin-org-make-owner-user-error' : undefined}>
        <legend className={styles.legend}>{t('admin.organizations.makeOwner.choose')}</legend>
        {list}
        {members.data && members.data.totalCount > PAGE_SIZE ? (
          <p className={styles.note} data-cy="admin-org-make-owner-more">
            {t('admin.organizations.makeOwner.more', { count: PAGE_SIZE })}
          </p>
        ) : null}
        {selected ? (
          <p className={styles.note} role="status" data-cy="admin-org-make-owner-selected">
            {t('admin.organizations.makeOwner.selected', { email: selected.email })}
          </p>
        ) : null}
        {errors.user ? (
          <p id="admin-org-make-owner-user-error" className={styles.error} role="alert" data-cy="admin-org-make-owner-user-error">
            {errors.user}
          </p>
        ) : null}
      </fieldset>

      {owners.length > 0 ? (
        <fieldset className={styles.group} data-cy="admin-org-make-owner-present">
          <legend className={styles.legend}>{t('admin.organizations.makeOwner.presentLegend')}</legend>
          {(['replace', 'add'] as const).map((value) => (
            <label key={value} className={styles.option}>
              <input
                type="radio"
                name="admin-org-make-owner-mode"
                value={value}
                checked={mode === value}
                onChange={() => {
                  setMode(value);
                  setErrors({});
                }}
                data-cy={`admin-org-make-owner-mode-${value}`}
              />
              <span className={styles.text}>
                {value === 'add'
                  ? t('admin.organizations.makeOwner.add')
                  : owners.length === 1 && defaultReplaced
                    ? t('admin.organizations.makeOwner.replaceOne', { email: defaultReplaced.email })
                    : t('admin.organizations.makeOwner.replace')}
              </span>
            </label>
          ))}
        </fieldset>
      ) : null}
      {replaced && owners.length > 1 ? (
        <>
          <Select
            label={t('admin.organizations.makeOwner.replaceWhich')}
            value={replaced.userId}
            options={owners.map((owner) => ({
              value: owner.userId,
              label: owner.displayName ? `${owner.displayName} (${owner.email})` : owner.email,
            }))}
            onChange={(event) => {
              setReplacedId(event.target.value);
            }}
            data-cy="admin-org-make-owner-replace-select"
          />
          {/* A narrow select cuts the chosen option off: say who it is in full. */}
          <p className={styles.note} data-cy="admin-org-make-owner-replace-chosen">
            {replaced.displayName ? `${replaced.displayName} · ${replaced.email}` : replaced.email}
          </p>
        </>
      ) : null}

      <Input
        label={t('admin.organizations.admins.userLimit.label')}
        type="number"
        inputMode="numeric"
        min={0}
        max={10000}
        step={1}
        value={limitText}
        onChange={(event) => {
          setTypedLimit(event.target.value);
        }}
        autoComplete="off"
        required
        hint={t('admin.organizations.admins.userLimit.hint')}
        {...(errors.userLimit ? { error: errors.userLimit } : {})}
        data-cy="admin-org-make-owner-limit"
      />

      <ul id="admin-org-make-owner-effects" className={styles.effects} data-cy="admin-org-make-owner-effects">
        {effects.map((effect) => (
          <li key={effect.key} data-cy={`admin-org-make-owner-effect-${effect.key}`}>
            {effect.text}
          </li>
        ))}
      </ul>

      {errors.form ? (
        <p className={userStyles.formError} role="alert" data-cy="admin-org-make-owner-error">
          {errors.form}
        </p>
      ) : null}
      <div className={userStyles.formActions}>
        <ModalCancel size="md" onClose={onClose} data-cy="admin-org-make-owner-cancel" />
        <Button
          type="submit"
          variant="primary"
          size="md"
          loading={assign.isPending}
          aria-describedby="admin-org-make-owner-effects"
          data-cy="admin-org-make-owner-submit"
        >
          {t('admin.organizations.makeOwner.submit')}
        </Button>
      </div>
    </form>
  );
}
