import { useTranslation } from 'react-i18next';
import { useGetCompanyUserShoppingList } from '../../api/generated/endpoints/company/company';
import { QueryErrorView } from '../../app/QueryErrorView';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { ShoppingListView } from '../shoppingList/ShoppingListView';
import styles from './Company.module.css';
import { CompanyShoppingListBuilder } from './CompanyShoppingListBuilder';

export interface CompanyShoppingPanelProps {
  userId: string;
}

/** The member's shopping list (read-only) and the builder that adds missing products to it. */
export function CompanyShoppingPanel({ userId }: CompanyShoppingPanelProps) {
  const { t } = useTranslation();
  const query = useGetCompanyUserShoppingList(userId, { query: { staleTime: 0 } });

  let list;
  if (query.isPending) {
    list = (
      <SkeletonGroup label={t('common.loading')} data-cy="company-shopping-loading">
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  } else if (query.isError) {
    list = (
      <QueryErrorView
        error={query.error}
        onRetry={() => {
          void query.refetch();
        }}
      />
    );
  } else {
    list = <ShoppingListView list={query.data} variant="section" canPrint={false} fridgeEmpty={false} readOnly />;
  }

  return (
    <div className={styles.cardColumn} data-cy="company-shopping">
      {list}
      <CompanyShoppingListBuilder userId={userId} />
    </div>
  );
}
