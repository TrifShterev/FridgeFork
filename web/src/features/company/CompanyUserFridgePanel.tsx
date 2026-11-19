import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';
import {
  useAddCompanyFridgeItems,
  useGetCompanyUserFridge,
  useListCompanyUserFridges,
  useRemoveCompanyFridgeItem,
  useUpdateCompanyFridgeItem,
} from '../../api/generated/endpoints/company/company';
import type { FridgeSummaryDto } from '../../api/generated/model/fridgeSummaryDto';
import type { UserFridgeItemDto } from '../../api/generated/model/userFridgeItemDto';
import { isApiError } from '../../api/problem';
import { QueryErrorView } from '../../app/QueryErrorView';
import { Select } from '../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { useToast } from '../../ui/Toast/toastContext';
import { markAdded, useAddedSignal } from '../fridge/addedSignal';
import { FridgeItemsView } from '../fridge/FridgeItemsView';
import type { FridgeItem } from '../fridge/fridgeStore';
import { CompanyAddProduct } from './CompanyAddProduct';
import { describeCompanyError, invalidateCompany } from './companyErrors';
import styles from './Company.module.css';

export interface CompanyUserFridgePanelProps {
  userId: string;
}

function toFridgeItem(item: UserFridgeItemDto): FridgeItem {
  return {
    productId: item.productId,
    name: item.name,
    category: item.category,
    isPantryStaple: item.isPantryStaple,
    ...(item.quantity ? { quantity: item.quantity } : {}),
    ...(item.expiresOn ? { expiresOn: item.expiresOn } : {}),
  };
}

/** The member's fridge picker and the selected fridge's products. Products can be added, edited and removed; the fridge itself is read-only. */
export function CompanyUserFridgePanel({ userId }: CompanyUserFridgePanelProps) {
  const { t } = useTranslation();
  const fridges = useListCompanyUserFridges(userId, { query: { staleTime: 15_000 } });
  const [chosen, setChosen] = useState<string | null>(null);

  if (fridges.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} data-cy="company-fridge-loading">
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  }
  if (fridges.isError) {
    return (
      <QueryErrorView
        error={fridges.error}
        onRetry={() => {
          void fridges.refetch();
        }}
      />
    );
  }

  const list = fridges.data.fridges;
  const selected = list.find((fridge) => fridge.id === chosen) ?? list.find((fridge) => fridge.id === fridges.data.activeFridgeId) ?? list[0];
  if (!selected) {
    return (
      <p className={styles.hint} data-cy="company-fridge-none">
        {t('company.fridge.none')}
      </p>
    );
  }

  return (
    <div className={styles.card} data-cy="company-fridge-panel">
      <FridgePicker fridges={list} value={selected.id} onChange={setChosen} />
      <SelectedFridge key={selected.id} userId={userId} fridge={selected} />
    </div>
  );
}

function fridgeName(t: TFunction, fridge: FridgeSummaryDto): string {
  if (fridge.name !== null && fridge.name.trim() !== '') return fridge.name;
  return fridge.isMain ? t('company.fridge.main') : t('company.fridge.unnamed');
}

interface FridgePickerProps {
  fridges: readonly FridgeSummaryDto[];
  value: string;
  onChange: (id: string) => void;
}

function FridgePicker({ fridges, value, onChange }: FridgePickerProps) {
  const { t } = useTranslation();
  return (
    <Select
      label={t('company.fridge.choose')}
      value={value}
      options={fridges.map((fridge) => ({
        value: fridge.id,
        label: `${fridgeName(t, fridge)} (${t('common.productCount', { count: fridge.itemCount })})`,
      }))}
      onChange={(event) => {
        onChange(event.target.value);
      }}
      data-cy="company-fridge-picker"
    />
  );
}

interface SelectedFridgeProps {
  userId: string;
  fridge: FridgeSummaryDto;
}

function SelectedFridge({ userId, fridge }: SelectedFridgeProps) {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const query = useGetCompanyUserFridge(userId, fridge.id, { query: { staleTime: 0 } });
  const add = useAddCompanyFridgeItems();
  const update = useUpdateCompanyFridgeItem();
  const remove = useRemoveCompanyFridgeItem();
  const added = useAddedSignal();

  const showError = (failure: unknown) => {
    toast.show({ message: describeCompanyError(t, failure), tone: 'error', 'data-cy': 'company-fridge-error' });
  };
  const refresh = () => {
    invalidateCompany(queryClient);
  };

  if (query.isPending) {
    return <FridgeItemsView items={[]} loading onRemove={() => undefined} />;
  }
  if (query.isError) {
    return (
      <QueryErrorView
        error={query.error}
        onRetry={() => {
          void query.refetch();
        }}
      />
    );
  }

  const { items, maxItems } = query.data;
  const view = items.map(toFridgeItem);

  return (
    <div className={styles.fridgeEdit} data-cy="company-fridge-edit">
      <p className={styles.hint} data-cy="company-fridge-count">
        {t('company.fridge.count', { count: items.length, max: maxItems })}
      </p>
      <CompanyAddProduct
        maxItems={maxItems}
        onAdd={async (product, quantity) => {
          try {
            await add.mutateAsync({
              userId,
              fridgeId: fridge.id,
              data: { items: [{ productId: product.id, ...(quantity ? { quantity } : {}) }], guestMerge: false },
            });
          } catch (failure) {
            if (isApiError(failure) && failure.status === 409 && failure.problem.code === 'fridge-full') return 'full';
            throw failure;
          }
          markAdded(product.id);
          toast.show({ message: t('company.fridge.saved'), tone: 'success', 'data-cy': 'company-fridge-saved' });
          refresh();
          return 'added';
        }}
      />
      <FridgeItemsView
        items={view}
        added={added}
        editExpiry
        onRemove={(productId) => {
          remove.mutate(
            { userId, fridgeId: fridge.id, productId },
            { onSuccess: refresh, onError: showError },
          );
        }}
        onSetExpiry={async (productId, expiresOn) => {
          await update.mutateAsync({
            userId,
            fridgeId: fridge.id,
            productId,
            data: expiresOn === null ? { clearExpiresOn: true } : { expiresOn },
          });
          refresh();
        }}
        onSetQuantity={async (productId, quantity) => {
          await update.mutateAsync({
            userId,
            fridgeId: fridge.id,
            productId,
            data: quantity === null ? { clearQuantity: true } : { quantity },
          });
          refresh();
        }}
      />
    </div>
  );
}
