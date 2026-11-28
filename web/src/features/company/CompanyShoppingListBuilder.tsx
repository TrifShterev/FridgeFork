import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { BLOG_ARTICLE } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
import {
  useBuildCompanyShoppingList,
  useListCompanyUserFridges,
  useListCompanyUserMenus,
  usePreviewCompanyShoppingList,
} from '../../api/generated/endpoints/company/company';
import type { CompanyShoppingListPreviewResponse } from '../../api/generated/model/companyShoppingListPreviewResponse';
import type { CompanyShoppingListRequest } from '../../api/generated/model/companyShoppingListRequest';
import { KitchenMenuKind } from '../../api/generated/model/kitchenMenuKind';
import type { KitchenMenuDto } from '../../api/generated/model/kitchenMenuDto';
import type { QuantityDto } from '../../api/generated/model/quantityDto';
import { isApiError } from '../../api/problem';
import { useLanguage } from '../../i18n/useLanguage';
import { addDays } from '../kitchen/planner/plannerDates';
import { todayIso } from '../../lib/dates';
import { formatQuantity } from '../../lib/quantity';
import { Button } from '../../ui/Button/Button';
import { Checkbox } from '../../ui/Checkbox/Checkbox';
import { useToast } from '../../ui/Toast/toastContext';
import { useMenuTitle } from '../kitchen/kitchenText';
import styles from './Company.module.css';
import { describeCompanyError, invalidateCompany } from './companyErrors';
import { CompanyDateRange } from './CompanyDateRange';
import { rangeProblem, type DateRange } from './companyRange';

/** The most menus of one kind a single build accepts. */
const MAX_IDS = 50;

export interface CompanyShoppingListBuilderProps {
  userId: string;
}

function toggled(list: readonly string[], id: string, on: boolean): string[] {
  return on ? [...list.filter((value) => value !== id), id] : list.filter((value) => value !== id);
}

/** What the plan needs, as "200 g + 1 pc" (empty when no amount). */
function amounts(t: ReturnType<typeof useTranslation>['t'], lang: string, quantities: readonly QuantityDto[]): string {
  return quantities
    .map((quantity) => formatQuantity(t, lang, quantity))
    .filter((text) => text !== '')
    .join(' + ');
}

/**
 * Builds the member's shopping list from their custom menus, saved menus and/or a meal-plan range, compared with
 * one of their fridges. Preview first (coverage and the projected total against the limit), then add. The missing
 * products go onto the member's own list; nothing else about the member changes.
 */
export function CompanyShoppingListBuilder({ userId }: CompanyShoppingListBuilderProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const menuTitle = useMenuTitle();
  const menus = useListCompanyUserMenus(userId, { query: { staleTime: 15_000 } });
  const fridges = useListCompanyUserFridges(userId, { query: { staleTime: 15_000 } });
  const preview = usePreviewCompanyShoppingList();
  const build = useBuildCompanyShoppingList();

  const [customIds, setCustomIds] = useState<string[]>([]);
  const [savedIds, setSavedIds] = useState<string[]>([]);
  const [useRange, setUseRange] = useState(false);
  const [range, setRange] = useState<DateRange>(() => {
    const from = todayIso();
    return { from, to: addDays(from, 6) };
  });
  const [fridgeChoice, setFridgeChoice] = useState<string | null>(null);
  const [result, setResult] = useState<CompanyShoppingListPreviewResponse | null>(null);
  const [error, setError] = useState<string | null>(null);

  const all: readonly KitchenMenuDto[] = menus.data?.menus ?? [];
  const customMenus = all.filter((menu) => menu.kind === KitchenMenuKind.custom);
  const savedMenus = all.filter((menu) => menu.kind === KitchenMenuKind.generated);
  const fridgeList = fridges.data?.fridges ?? [];
  const fridgeId = fridgeChoice ?? fridges.data?.activeFridgeId ?? fridgeList[0]?.id ?? '';

  const rangeError = useRange ? rangeProblem(range) : null;
  const hasSource = customIds.length > 0 || savedIds.length > 0 || (useRange && rangeError === null);
  const tooMany = customIds.length > MAX_IDS || savedIds.length > MAX_IDS;
  const ready = hasSource && fridgeId !== '' && rangeError === null && !tooMany;

  const request = (): CompanyShoppingListRequest => ({
    fridgeId,
    customMenuIds: customIds.length > 0 ? customIds : null,
    savedMenuIds: savedIds.length > 0 ? savedIds : null,
    mealPlan: useRange ? range : null,
  });

  /** A changed selection makes the shown preview stale. */
  const changed = () => {
    setResult(null);
    setError(null);
  };

  const runPreview = () => {
    setError(null);
    preview.mutate(
      { userId, data: request() },
      {
        onSuccess: setResult,
        onError: (failure) => {
          setResult(null);
          setError(describeCompanyError(t, failure));
        },
      },
    );
  };

  const runBuild = () => {
    setError(null);
    build.mutate(
      { userId, data: request() },
      {
        onSuccess: (done) => {
          setResult(null);
          toast.show({
            message: t('company.shopping.done', { added: done.added, updated: done.updated, skipped: done.skippedCount }),
            tone: 'success',
            'data-cy': 'company-shopping-built-toast',
          });
          invalidateCompany(queryClient);
        },
        onError: (failure) => {
          if (isApiError(failure) && failure.status === 409 && failure.problem.code === 'shopping-list-full') {
            setError(t('company.errors.shopping-list-full'));
          } else setError(describeCompanyError(t, failure));
        },
      },
    );
  };

  const overLimit = result !== null && result.projectedTotal > result.limit;

  return (
    <section className={styles.card} aria-labelledby="company-shopping-builder-title" data-cy="company-shopping-builder">
      <h2 id="company-shopping-builder-title" className={styles.cardTitle}>
        {t('company.shopping.title')}
      </h2>
      <p className={styles.hint}>{t('company.shopping.lead')}</p>
      <BlogLink article={BLOG_ARTICLE.restaurantKitchens} textKey="blogLinks.companyLists" data-cy="company-shopping-blog-link" />

      <fieldset className={styles.fieldset} data-cy="company-shopping-custom">
        <legend className={styles.legend}>{t('company.shopping.chooseMenus')}</legend>
        {customMenus.length === 0 ? (
          <p className={styles.hint}>{t('company.menus.empty')}</p>
        ) : (
          <ul className={styles.checkList}>
            {customMenus.map((menu) => (
              <li key={menu.id}>
                <Checkbox
                  checked={customIds.includes(menu.id)}
                  onChange={(on) => {
                    setCustomIds((list) => toggled(list, menu.id, on));
                    changed();
                  }}
                  label={menuTitle(menu)}
                  data-cy="company-shopping-custom-menu"
                />
              </li>
            ))}
          </ul>
        )}
      </fieldset>

      <fieldset className={styles.fieldset} data-cy="company-shopping-saved">
        <legend className={styles.legend}>{t('company.shopping.chooseSaved')}</legend>
        {savedMenus.length === 0 ? (
          <p className={styles.hint}>{t('company.menus.empty')}</p>
        ) : (
          <ul className={styles.checkList}>
            {savedMenus.map((menu) => (
              <li key={menu.id}>
                <Checkbox
                  checked={savedIds.includes(menu.id)}
                  onChange={(on) => {
                    setSavedIds((list) => toggled(list, menu.id, on));
                    changed();
                  }}
                  label={menuTitle(menu)}
                  data-cy="company-shopping-saved-menu"
                />
              </li>
            ))}
          </ul>
        )}
      </fieldset>
      {tooMany ? (
        <p className={styles.warn} role="alert" data-cy="company-shopping-too-many">
          {t('company.shopping.tooMany', { max: MAX_IDS })}
        </p>
      ) : null}

      <fieldset className={styles.fieldset} data-cy="company-shopping-plan">
        <legend className={styles.legend}>{t('company.shopping.range')}</legend>
        <Checkbox
          checked={useRange}
          onChange={(on) => {
            setUseRange(on);
            changed();
          }}
          label={t('company.shopping.useRange')}
          data-cy="company-shopping-use-range"
        />
        {useRange ? (
          <CompanyDateRange
            value={range}
            onChange={(next) => {
              setRange(next);
              changed();
            }}
            data-cy="company-shopping-range"
          />
        ) : null}
      </fieldset>

      <fieldset className={styles.fieldset} data-cy="company-shopping-fridge">
        <legend className={styles.legend}>{t('company.shopping.fridge')}</legend>
        {fridgeList.map((fridge) => {
          const name = fridge.name?.trim() ? fridge.name : fridge.isMain ? t('company.fridge.main') : t('company.fridge.unnamed');
          return (
            <label key={fridge.id} className={styles.radioRow}>
              <input
                type="radio"
                name={`company-shopping-fridge-${userId}`}
                checked={fridge.id === fridgeId}
                onChange={() => {
                  setFridgeChoice(fridge.id);
                  changed();
                }}
                data-cy="company-shopping-fridge-option"
              />
              <span>
                {name} ({t('common.productCount', { count: fridge.itemCount })})
              </span>
            </label>
          );
        })}
      </fieldset>

      {!hasSource ? (
        <p className={styles.hint} data-cy="company-shopping-pick-source">
          {t('company.shopping.pickSource')}
        </p>
      ) : null}

      <div>
        <Button variant="outline" size="md" disabled={!ready} loading={preview.isPending} onClick={runPreview} data-cy="company-shopping-preview">
          {t('company.shopping.preview')}
        </Button>
      </div>

      {error ? (
        <p className={styles.warn} role="alert" data-cy="company-shopping-error">
          {error}
        </p>
      ) : null}

      {result ? (
        <div className={styles.cardColumn} data-cy="company-shopping-result">
          <ul className={styles.summary} aria-label={t('company.shopping.summary')}>
            <li data-cy="company-shopping-recipes">{t('company.shopping.recipeCount', { count: result.recipeCount })}</li>
            {result.skippedCount > 0 ? (
              <li data-cy="company-shopping-skipped">{t('company.shopping.skipped', { count: result.skippedCount })}</li>
            ) : null}
            <li data-cy="company-shopping-to-buy">{t('company.shopping.toBuyCount', { count: result.toBuyCount })}</li>
            <li data-cy="company-shopping-in-fridge">{t('company.shopping.inFridgeCount', { count: result.inFridgeCount })}</li>
            <li data-cy="company-shopping-partly">{t('company.shopping.partlyCount', { count: result.partlyInFridgeCount })}</li>
          </ul>

          {result.items.length === 0 ? (
            <p className={styles.hint} data-cy="company-shopping-nothing">
              {t('company.shopping.nothing')}
            </p>
          ) : (
            <div className={styles.tableWrap}>
              <table className={styles.table} data-cy="company-shopping-table">
                <thead>
                  <tr>
                    <th scope="col">{t('company.shopping.columns.product')}</th>
                    <th scope="col">{t('company.shopping.columns.coverage')}</th>
                    <th scope="col">{t('company.shopping.columns.need')}</th>
                    <th scope="col">{t('company.shopping.columns.fridge')}</th>
                    <th scope="col">{t('company.shopping.columns.toBuy')}</th>
                  </tr>
                </thead>
                <tbody>
                  {result.items.map((item) => (
                    <tr key={item.productId} data-cy="company-shopping-row" data-coverage={item.coverage}>
                      <th scope="row">
                        {item.name}
                        {item.alreadyOnList ? ` (${t('company.shopping.alreadyOnList')})` : ''}
                      </th>
                      <td>{t(`company.shopping.coverage.${item.coverage}`)}</td>
                      <td>{amounts(t, lang, item.need)}</td>
                      <td>{formatQuantity(t, lang, item.fridge)}</td>
                      <td>{amounts(t, lang, item.toBuy)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}

          <p className={overLimit ? styles.warn : styles.hint} role={overLimit ? 'alert' : 'status'} data-cy="company-shopping-projected">
            {t('company.shopping.projected', { projected: result.projectedTotal, limit: result.limit, current: result.currentTotal })}
            {overLimit ? ` ${t('company.shopping.full')}` : ''}
          </p>

          <div>
            <Button variant="primary" size="md" loading={build.isPending} disabled={!ready} onClick={runBuild} data-cy="company-shopping-build">
              {t('company.shopping.build')}
            </Button>
          </div>
        </div>
      ) : null}
    </section>
  );
}
