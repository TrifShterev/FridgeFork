import { useEffect, useMemo, useRef } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, useLocation } from 'react-router';
import { useIsBootstrapping, useIsSignedIn } from '../../api/authToken';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { CategoryDot } from '../../ui/CategoryDot/CategoryDot';
import { formatDate } from '../../ui/format';
import { PrintIcon } from '../../ui/Icon/icons';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { useCurrentUser } from '../auth/session';
import { amountLabel, groupItems } from './shoppingListModel';
import styles from './ShoppingListPrintPage.module.css';
import { useShoppingList } from './useShoppingList';

function PrintSkeleton({ label }: { label: string }) {
  return (
    <SkeletonGroup label={label} className={styles.page} data-cy="shopping-list-print-loading">
      <Skeleton shape="heading" width="md" />
      <Skeleton width="lg" />
      <Skeleton width="full" />
    </SkeletonGroup>
  );
}

/**
 * /:lang/shopping-list/print: the products still to buy on a clean page. It opens the browser print dialog once,
 * as soon as the list is on screen, and needs the print capability (User and above). Buttons stay off the paper.
 */
export function ShoppingListPrintPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const location = useLocation();
  const signedIn = useIsSignedIn();
  const bootstrapping = useIsBootstrapping();
  const user = useCurrentUser();
  const query = useShoppingList(signedIn);
  const printed = useRef(false);
  const list = query.data;
  const canPrint = user?.capabilities.canPrintShoppingList === true;

  // Only what is still to buy goes on paper.
  const groups = useMemo(() => groupItems((list?.items ?? []).filter((item) => !item.isChecked)), [list]);
  const hasItems = groups.length > 0;

  useEffect(() => {
    if (printed.current || !canPrint || !hasItems) return;
    printed.current = true;
    window.print();
  }, [canPrint, hasItems]);

  if (bootstrapping) return <PrintSkeleton label={t('common.loading')} />;
  if (!signedIn) {
    const next = encodeURIComponent(`${location.pathname}${location.search}`);
    return <Navigate to={`${paths.login(lang)}?next=${next}`} replace />;
  }
  if (user === null) return <PrintSkeleton label={t('common.loading')} />;
  if (!canPrint) return <Navigate to={paths.shoppingList(lang)} replace />;
  if (query.isError && !list) {
    return (
      <QueryErrorView
        error={query.error}
        onRetry={() => {
          void query.refetch();
        }}
      />
    );
  }
  if (!list) return <PrintSkeleton label={t('common.loading')} />;

  return (
    <div className={styles.page} data-cy="shopping-list-print-page">
      <header className={styles.head}>
        <h1 className={styles.title} data-cy="shopping-list-print-title">
          {t('shoppingList.printTitle', { date: formatDate(lang, new Date().toISOString()) })}
        </h1>
        <div className={styles.actions}>
          {hasItems ? (
            <Button
              variant="primary"
              size="lg"
              iconStart={<PrintIcon size={18} />}
              onClick={() => {
                window.print();
              }}
              data-cy="shopping-list-print-now"
            >
              {t('shoppingList.printNow')}
            </Button>
          ) : null}
          <ButtonLink to={paths.shoppingList(lang)} variant="outline" size="lg" data-cy="shopping-list-print-back">
            {t('shoppingList.printBack')}
          </ButtonLink>
        </div>
      </header>

      {hasItems ? (
        <div className={styles.groups} data-cy="shopping-list-print-groups">
          {groups.map(({ category, items }) => (
            <section key={category} className={styles.group} data-cy="shopping-list-print-group">
              <h2 className={styles.groupTitle}>
                <CategoryDot category={category} />
                {t(`category.${category}`)}
              </h2>
              <ul className={styles.items}>
                {items.map((item) => {
                  const amount = amountLabel(t, lang, item);
                  const titles = item.sources.flatMap((source) => (source.title === null ? [] : [source.title]));
                  return (
                    <li key={item.productId} className={styles.line} data-cy="shopping-list-print-item">
                      <span className={styles.box} aria-hidden="true" />
                      <span className={styles.text}>
                        <span className={styles.name}>{item.name}</span>
                        {amount ? <span className={styles.amount}>{amount}</span> : null}
                        {titles.length > 0 ? (
                          <span className={styles.sources}>{t('shoppingList.forRecipes', { recipes: titles.join(', ') })}</span>
                        ) : null}
                      </span>
                    </li>
                  );
                })}
              </ul>
            </section>
          ))}
        </div>
      ) : (
        <p className={styles.nothing} data-cy="shopping-list-print-empty">
          {t('shoppingList.copyNothing')}
        </p>
      )}
    </div>
  );
}
