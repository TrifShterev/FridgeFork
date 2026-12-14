import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { getListUsersQueryKey, useSetUserPriceRegion } from '../../api/generated/endpoints/admin/admin';
import type { AdminUserDto } from '../../api/generated/model/adminUserDto';
import { PriceRegion } from '../../api/generated/model/priceRegion';
import { invalidatePlans } from '../../lib/usePlanPrices';
import { Button } from '../../ui/Button/Button';
import { Select } from '../../ui/Select/Select';
import { useToast } from '../../ui/Toast/toastContext';
import { describeAdminError } from './adminErrors';
import styles from '../billing/Billing.module.css';

/**
 * Admin: the price list an account is sold at (`europe` or `bulgaria`). It is set once at registration from the sign-up
 * country; only an Admin changes it, and a running subscription keeps the price it was bought at. The server checks the
 * rules (who may change whom), this only shows its answer.
 */
export function PriceRegionEditor({ user }: { user: AdminUserDto }) {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const save = useSetUserPriceRegion();
  const [saved, setSaved] = useState<PriceRegion>(user.priceRegion);
  const [region, setRegion] = useState<PriceRegion>(user.priceRegion);
  const [error, setError] = useState<string | null>(null);

  const submit = () => {
    setError(null);
    save.mutate(
      { id: user.id, data: { region } },
      {
        onSuccess: (updated) => {
          setSaved(updated.priceRegion);
          setRegion(updated.priceRegion);
          toast.show({ message: t('admin.priceRegion.saved', { email: user.email }), tone: 'success', 'data-cy': 'admin-price-region-toast' });
          void queryClient.invalidateQueries({ queryKey: [getListUsersQueryKey()[0]] });
          invalidatePlans(queryClient);
        },
        onError: (failure) => {
          setError(describeAdminError(t, failure));
        },
      },
    );
  };

  return (
    <section aria-labelledby="admin-price-region-title" data-cy="admin-price-region">
      <h3 id="admin-price-region-title" className={styles.h3}>
        {t('admin.priceRegion.title')}
      </h3>
      <p className={styles.small}>{t('admin.priceRegion.lead')}</p>
      <Select
        label={t('admin.priceRegion.label')}
        value={region}
        options={[
          { value: PriceRegion.europe, label: t('admin.priceRegion.europe') },
          { value: PriceRegion.bulgaria, label: t('admin.priceRegion.bulgaria') },
        ]}
        onChange={(event) => {
          setRegion(event.target.value === PriceRegion.bulgaria ? PriceRegion.bulgaria : PriceRegion.europe);
        }}
        data-cy="admin-price-region-select"
      />
      {error ? (
        <p className={styles.error} role="alert" data-cy="admin-price-region-error">
          {error}
        </p>
      ) : null}
      <div className={styles.actions}>
        <Button variant="outline" size="md" loading={save.isPending} disabled={region === saved} onClick={submit} data-cy="admin-price-region-save">
          {t('admin.priceRegion.save')}
        </Button>
      </div>
    </section>
  );
}
