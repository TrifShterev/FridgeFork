import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import {
  getGetNutritionProductQueryKey,
  getGetNutritionReviewStatsQueryKey,
  getListNutritionReviewQueryKey,
  useChangeNutritionFood,
  useConfirmNutritionMatch,
  useDeleteNutritionUnitWeight,
  useGetNutritionProduct,
  useListNutritionSources,
  useMarkNutritionNoMatch,
  usePreviewNutritionChange,
  useResetNutritionMatch,
  useSaveNutritionUnitWeight,
  useSetNutritionDefaultAmount,
  useSetNutritionDensity,
  useSetNutritionNegligible,
  useSetNutritionYieldGroup,
} from '../../../api/generated/endpoints/admin/admin';
import type { NutritionFoodSummaryDto } from '../../../api/generated/model/nutritionFoodSummaryDto';
import type { NutritionPreviewResponse } from '../../../api/generated/model/nutritionPreviewResponse';
import type { NutritionProductDetailResponse } from '../../../api/generated/model/nutritionProductDetailResponse';
import type { NutritionProductStateResponse } from '../../../api/generated/model/nutritionProductStateResponse';
import type { PreviewNutritionRequest } from '../../../api/generated/model/previewNutritionRequest';
import type { Unit } from '../../../api/generated/model/unit';
import type { YieldGroup } from '../../../api/generated/model/yieldGroup';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { useLanguage } from '../../../i18n/useLanguage';
import { Button } from '../../../ui/Button/Button';
import { Input } from '../../../ui/Input/Input';
import { Modal } from '../../../ui/Modal/Modal';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { Tag } from '../../../ui/Tag/Tag';
import { useToast } from '../../../ui/Toast/toastContext';
import userStyles from '../AdminUsers.module.css';
import { FoodSummaryLine, NutritionFoodSearch } from './NutritionFoodSearch';
import { NutritionPreview } from './NutritionPreview';
import { NutritionUnitWeights } from './NutritionUnitWeights';
import { NutritionYieldGroup } from './NutritionYieldGroup';
import { describeNutritionError, formatNumber, isStale, otherNames, parseDecimal, pickName, valuesLine } from './nutritionHelpers';
import styles from './Nutrition.module.css';

/** A change that is previewed first and saved only when the admin applies it. */
type Change =
  | { kind: 'confirm' }
  | { kind: 'food'; food: NutritionFoodSummaryDto }
  | { kind: 'noMatch' }
  | { kind: 'negligible'; value: boolean }
  | { kind: 'density'; value: number | null }
  | { kind: 'defaultAmount'; value: number | null }
  | { kind: 'unitWeight'; unit: Unit; grams: number | null };

const EMPTY_REQUEST: PreviewNutritionRequest = {
  foodId: null,
  noMatch: null,
  confirm: null,
  isNegligible: null,
  densityGPerMl: null,
  defaultAmountGrams: null,
  unitWeights: null,
};

function previewRequest(change: Change, detail: NutritionProductDetailResponse): PreviewNutritionRequest {
  switch (change.kind) {
    case 'confirm':
      return { ...EMPTY_REQUEST, confirm: true };
    case 'food':
      return { ...EMPTY_REQUEST, foodId: change.food.foodId };
    case 'noMatch':
      return { ...EMPTY_REQUEST, noMatch: true };
    case 'negligible':
      return { ...EMPTY_REQUEST, isNegligible: change.value };
    case 'density':
      return { ...EMPTY_REQUEST, densityGPerMl: change.value };
    case 'defaultAmount':
      return { ...EMPTY_REQUEST, defaultAmountGrams: change.value };
    case 'unitWeight': {
      const stored = detail.unitWeights.find((weight) => weight.unit === change.unit)?.gramsPerUnit;
      const grams = change.grams ?? stored;
      return { ...EMPTY_REQUEST, unitWeights: grams === undefined ? null : [{ unit: change.unit, gramsPerUnit: grams }] };
    }
  }
}

interface DetailProps {
  productId: string;
  onClose: () => void;
}

/** The review panel of one product: match, candidates, density, unit weights, conversions, examples and a preview. */
export function NutritionDetail({ productId, onClose }: DetailProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const params = { lang };
  const detail = useGetNutritionProduct(productId, params, { query: { staleTime: 0 } });
  const sources = useListNutritionSources({ query: { staleTime: 60_000 } });
  const headingRef = useRef<HTMLHeadingElement>(null);
  const cancelRef = useRef<HTMLButtonElement>(null);
  const deleteCancelRef = useRef<HTMLButtonElement>(null);

  const preview = usePreviewNutritionChange();
  const confirmMatch = useConfirmNutritionMatch();
  const changeFood = useChangeNutritionFood();
  const noMatch = useMarkNutritionNoMatch();
  const negligible = useSetNutritionNegligible();
  const density = useSetNutritionDensity();
  const defaultAmount = useSetNutritionDefaultAmount();
  const saveWeight = useSaveNutritionUnitWeight();
  const deleteWeight = useDeleteNutritionUnitWeight();
  const reset = useResetNutritionMatch();
  const yieldGroup = useSetNutritionYieldGroup();

  const [pending, setPending] = useState<{ change: Change; summary: string } | null>(null);
  const [previewData, setPreviewData] = useState<NutritionPreviewResponse | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [confirmReset, setConfirmReset] = useState(false);
  const [deleteUnit, setDeleteUnit] = useState<Unit | null>(null);

  const data = detail.data;
  const rowVersion = data?.product.rowVersion ?? null;
  const busy =
    confirmMatch.isPending || changeFood.isPending || noMatch.isPending || negligible.isPending || density.isPending || defaultAmount.isPending || saveWeight.isPending || deleteWeight.isPending || reset.isPending || yieldGroup.isPending;

  useEffect(() => {
    headingRef.current?.focus();
  }, [productId]);

  // null = show the stored density; a string = what the admin has typed.
  const [densityDraft, setDensityDraft] = useState<string | null>(null);
  const storedDensity = data?.product.profile.densityGPerMl;
  const densityText =
    densityDraft ?? (storedDensity === null || storedDensity === undefined ? '' : String(storedDensity).replace('.', lang === 'en' ? '.' : ','));

  const [amountDraft, setAmountDraft] = useState<string | null>(null);
  const storedAmount = data?.product.profile.defaultAmountGrams;
  const amountText =
    amountDraft ?? (storedAmount === null || storedAmount === undefined ? '' : String(storedAmount).replace('.', lang === 'en' ? '.' : ','));

  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: getListNutritionReviewQueryKey() });
    void queryClient.invalidateQueries({ queryKey: getGetNutritionReviewStatsQueryKey() });
    void queryClient.invalidateQueries({ queryKey: getGetNutritionProductQueryKey(productId) });
  };

  const savedToast = (result: NutritionProductStateResponse | undefined) => {
    const stale = result?.recipesMarkedStale ?? 0;
    toast.show({
      tone: 'success',
      message: stale > 0 ? t('admin.nutrition.saved', { count: stale }) : t('admin.nutrition.savedPlain'),
      'data-cy': 'nutrition-toast-saved',
    });
  };

  // A label has no preview and no row version of its own, but it changes the product's: take the new one at once.
  const saveYieldGroup = (value: YieldGroup | null, onSaved: () => void) => {
    setError(null);
    yieldGroup.mutate(
      { id: productId, data: { yieldGroup: value } },
      {
        onSuccess: (result) => {
          queryClient.setQueriesData<NutritionProductDetailResponse>({ queryKey: getGetNutritionProductQueryKey(productId) }, (old) =>
            old ? { ...old, product: result.product } : old,
          );
          onSaved();
          refresh();
          savedToast(result);
        },
      },
    );
  };

  const done = (result: NutritionProductStateResponse | undefined) => {
    setPending(null);
    setPreviewData(null);
    setError(null);
    setConfirmReset(false);
    setDeleteUnit(null);
    setDensityDraft(null);
    setAmountDraft(null);
    refresh();
    savedToast(result);
  };

  const failed = (failure: unknown) => {
    setConfirmReset(false);
    setDeleteUnit(null);
    setError(describeNutritionError(t, failure));
    // Someone else changed the product: show the current state instead of the old one.
    if (isStale(failure)) {
      setPending(null);
      setPreviewData(null);
      refresh();
    }
  };

  const startChange = (change: Change, summary: string) => {
    if (!data) return;
    setError(null);
    setPending({ change, summary });
    setPreviewData(null);
    preview.mutate(
      { id: productId, data: previewRequest(change, data), params },
      {
        onSuccess: (response) => {
          setPreviewData(response);
        },
        onError: (failure) => {
          setError(describeNutritionError(t, failure));
        },
      },
    );
  };

  const apply = () => {
    if (!pending) return;
    const change = pending.change;
    const options = { onSuccess: done, onError: failed };
    switch (change.kind) {
      case 'confirm':
        confirmMatch.mutate({ id: productId, data: { rowVersion } }, options);
        break;
      case 'food':
        changeFood.mutate({ id: productId, data: { rowVersion, foodId: change.food.foodId } }, options);
        break;
      case 'noMatch':
        noMatch.mutate({ id: productId, data: { rowVersion } }, options);
        break;
      case 'negligible':
        negligible.mutate({ id: productId, data: { rowVersion, isNegligible: change.value } }, options);
        break;
      case 'density':
        density.mutate({ id: productId, data: { rowVersion, densityGPerMl: change.value } }, options);
        break;
      case 'defaultAmount':
        defaultAmount.mutate({ id: productId, data: { rowVersion, defaultAmountGrams: change.value } }, options);
        break;
      case 'unitWeight':
        saveWeight.mutate({ id: productId, unit: change.unit, data: { rowVersion, gramsPerUnit: change.grams } }, options);
        break;
    }
  };

  const runReset = () => {
    reset.mutate({ id: productId, data: { rowVersion } }, { onSuccess: done, onError: failed });
  };
  const runDelete = () => {
    if (deleteUnit === null) return;
    // The row version is sent in the query string: the generated URL builder encodes it.
    deleteWeight.mutate(
      { id: productId, unit: deleteUnit, params: rowVersion === null ? {} : { rowVersion } },
      { onSuccess: done, onError: failed },
    );
  };

  let body;
  if (detail.isPending) {
    body = (
      <SkeletonGroup label={t('common.loading')} data-cy="nutrition-detail-loading">
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  } else if (detail.isError || !data) {
    body = (
      <QueryErrorView
        error={detail.error}
        onRetry={() => {
          void detail.refetch();
        }}
      />
    );
  } else {
    const profile = data.product.profile;
    const food = data.food;
    const attribution = food ? sources.data?.items.find((source) => source.code === food.food.source)?.attributionText : undefined;
    const densityNumber = parseDecimal(densityText);
    const densityInvalid = densityText.trim() !== '' && (densityNumber === null || densityNumber <= 0);
    const amountNumber = parseDecimal(amountText);
    const amountInvalid = amountText.trim() !== '' && (amountNumber === null || amountNumber < 0.1 || amountNumber > 1000);
    body = (
      <>
        <section className={styles.section} aria-labelledby="nutrition-match-title" data-cy="nutrition-current-match">
          <h3 id="nutrition-match-title">{t('admin.nutrition.detail.match')}</h3>
          <div className={styles.badges}>
            <Tag tone={profile.status === 'confirmed' ? 'success' : profile.status === 'suggested' ? 'notice' : 'neutral'} data-cy="nutrition-detail-status">
              {t(`admin.nutrition.status.${profile.status}`)}
            </Tag>
            {profile.method === null ? null : <Tag tone="neutral">{t(`admin.nutrition.method.${profile.method}`)}</Tag>}
            {profile.isNegligible ? <Tag tone="pantry">{t('admin.nutrition.negligible')}</Tag> : null}
          </div>
          {food ? (
            <>
              <FoodSummaryLine food={food.food} />
              <p className={styles.meta} data-cy="nutrition-food-credit">
                {t('admin.nutrition.detail.credit', { source: food.sourceName })}
                {food.citation ? ` ${food.citation}` : ''}
              </p>
              {attribution ? (
                <p className={styles.meta} data-cy="nutrition-source-attribution">
                  {attribution}
                </p>
              ) : null}
            </>
          ) : (
            <p className={styles.meta} data-cy="nutrition-no-food">
              {profile.status === 'noMatch' ? t('admin.nutrition.detail.noMatchSet') : t('admin.nutrition.detail.noFood')}
            </p>
          )}
          {profile.method === 'ai' && profile.aiReason ? (
            <p className={styles.meta} data-cy="nutrition-ai-reason">
              {t('admin.nutrition.detail.aiReason', {
                confidence: profile.aiConfidence === null ? '' : t(`admin.nutrition.confidence.${profile.aiConfidence}`),
                reason: profile.aiReason,
              })}
            </p>
          ) : null}
          <div className={styles.actions}>
            <Button
              disabled={busy || profile.status !== 'suggested'}
              onClick={() => {
                startChange({ kind: 'confirm' }, t('admin.nutrition.preview.confirmSummary'));
              }}
              data-cy="nutrition-action-confirm"
            >
              {t('admin.nutrition.actions.confirm')}
            </Button>
            <Button
              variant="outline"
              disabled={busy || profile.status === 'noMatch'}
              onClick={() => {
                startChange({ kind: 'noMatch' }, t('admin.nutrition.preview.noMatchSummary'));
              }}
              data-cy="nutrition-action-no-match"
            >
              {t('admin.nutrition.actions.noMatch')}
            </Button>
            <Button
              variant="outline"
              disabled={busy}
              aria-pressed={profile.isNegligible}
              onClick={() => {
                startChange(
                  { kind: 'negligible', value: !profile.isNegligible },
                  profile.isNegligible ? t('admin.nutrition.preview.negligibleOffSummary') : t('admin.nutrition.preview.negligibleOnSummary'),
                );
              }}
              data-cy="nutrition-action-negligible"
            >
              {profile.isNegligible ? t('admin.nutrition.actions.notNegligible') : t('admin.nutrition.actions.negligible')}
            </Button>
            <Button
              variant="ghost"
              disabled={busy || !data.product.hasProfile}
              onClick={() => {
                setConfirmReset(true);
              }}
              data-cy="nutrition-action-reset"
            >
              {t('admin.nutrition.actions.reset')}
            </Button>
          </div>
        </section>

        {pending === null ? null : (
          <NutritionPreview
            summary={pending.summary}
            loading={preview.isPending}
            error={error}
            data={previewData}
            applying={busy}
            onApply={apply}
            onCancel={() => {
              setPending(null);
              setPreviewData(null);
              setError(null);
            }}
          />
        )}
        {pending === null && error !== null ? (
          <p className={userStyles.formError} role="alert" data-cy="nutrition-error">
            {error}
          </p>
        ) : null}

        <NutritionYieldGroup
          profile={profile}
          busy={busy}
          saving={yieldGroup.isPending}
          error={yieldGroup.error ? describeNutritionError(t, yieldGroup.error) : null}
          onSave={saveYieldGroup}
        />

        <section className={styles.section} aria-labelledby="nutrition-candidates-title" data-cy="nutrition-candidates">
          <h3 id="nutrition-candidates-title">{t('admin.nutrition.detail.candidates')}</h3>
          {data.candidates.length === 0 ? (
            <p className={styles.meta}>{t('admin.nutrition.detail.noCandidates')}</p>
          ) : (
            <ul className={styles.candidates}>
              {data.candidates.map((candidate) => (
                <li
                  key={candidate.food.foodId}
                  className={candidate.isCurrent ? `${styles.candidate} ${styles.candidateCurrent}` : styles.candidate}
                  data-cy="nutrition-candidate"
                >
                  <FoodSummaryLine food={candidate.food} />
                  <Button
                    variant="secondary"
                    size="sm"
                    disabled={busy || candidate.isCurrent || !candidate.food.isUsable}
                    onClick={() => {
                      startChange({ kind: 'food', food: candidate.food }, t('admin.nutrition.preview.foodSummary', { name: pickName(candidate.food.names, lang)?.text ?? '' }));
                    }}
                    data-cy="nutrition-candidate-use"
                  >
                    {candidate.isCurrent ? t('admin.nutrition.detail.current') : t('admin.nutrition.food.pick')}
                  </Button>
                </li>
              ))}
            </ul>
          )}
        </section>

        <NutritionFoodSearch
          onPick={(picked) => {
            startChange({ kind: 'food', food: picked }, t('admin.nutrition.preview.foodSummary', { name: pickName(picked.names, lang)?.text ?? '' }));
          }}
        />

        <section className={styles.section} aria-labelledby="nutrition-density-title" data-cy="nutrition-density">
          <h3 id="nutrition-density-title">{t('admin.nutrition.density.title')}</h3>
          <div className={styles.inlineForm}>
            <Input
              label={t('admin.nutrition.density.label')}
              hint={profile.densitySource === null ? undefined : t(`admin.nutrition.density.source.${profile.densitySource}`)}
              error={densityInvalid ? t('admin.nutrition.density.invalid') : undefined}
              inputMode="decimal"
              value={densityText}
              onChange={(event) => {
                setDensityDraft(event.target.value);
              }}
              data-cy="nutrition-density-input"
            />
            <Button
              variant="secondary"
              disabled={busy || densityInvalid || densityNumber === profile.densityGPerMl || (densityNumber === null && profile.densityGPerMl === null)}
              onClick={() => {
                startChange({ kind: 'density', value: densityNumber }, t('admin.nutrition.preview.densitySummary'));
              }}
              data-cy="nutrition-density-save"
            >
              {t('admin.nutrition.density.review')}
            </Button>
          </div>
        </section>

        <section className={styles.section} aria-labelledby="nutrition-default-amount-title" data-cy="nutrition-default-amount">
          <h3 id="nutrition-default-amount-title">{t('admin.nutrition.defaultAmount.title')}</h3>
          <div className={styles.inlineForm}>
            <Input
              label={t('admin.nutrition.defaultAmount.label')}
              hint={t('admin.nutrition.defaultAmount.hint')}
              error={amountInvalid ? t('admin.nutrition.defaultAmount.invalid') : undefined}
              inputMode="decimal"
              value={amountText}
              onChange={(event) => {
                setAmountDraft(event.target.value);
              }}
              data-cy="nutrition-default-amount-input"
            />
            <Button
              variant="secondary"
              disabled={busy || amountInvalid || amountNumber === null || amountNumber === profile.defaultAmountGrams}
              onClick={() => {
                startChange({ kind: 'defaultAmount', value: amountNumber }, t('admin.nutrition.preview.defaultAmountSummary'));
              }}
              data-cy="nutrition-default-amount-save"
            >
              {t('admin.nutrition.density.review')}
            </Button>
            <Button
              variant="ghost"
              disabled={busy || profile.defaultAmountGrams === null}
              onClick={() => {
                setAmountDraft(null);
                startChange({ kind: 'defaultAmount', value: null }, t('admin.nutrition.preview.defaultAmountClearSummary'));
              }}
              data-cy="nutrition-default-amount-clear"
            >
              {t('admin.nutrition.defaultAmount.clear')}
            </Button>
          </div>
        </section>

        <NutritionUnitWeights
          weights={data.unitWeights}
          busy={busy}
          onSave={(unit, grams) => {
            startChange({ kind: 'unitWeight', unit, grams }, t('admin.nutrition.preview.weightSummary', { unit: t(`unit.${unit}`) }));
          }}
          onDelete={(unit) => {
            setDeleteUnit(unit);
          }}
        />

        <section className={styles.section} aria-labelledby="nutrition-units-title" data-cy="nutrition-units">
          <h3 id="nutrition-units-title">{t('admin.nutrition.units.title')}</h3>
          {data.units.length === 0 ? (
            <p className={styles.meta}>{t('admin.nutrition.units.empty')}</p>
          ) : (
            <div className={styles.scroll}>
              <table className={styles.table}>
                <thead>
                  <tr>
                    <th scope="col">{t('admin.nutrition.weights.unit')}</th>
                    <th scope="col" className={styles.num}>
                      {t('admin.nutrition.units.lines')}
                    </th>
                    <th scope="col">{t('admin.nutrition.units.conversion')}</th>
                  </tr>
                </thead>
                <tbody>
                  {data.units.map((usage) => (
                    <tr key={`${usage.unit}-${String(usage.isOptional)}-${String(usage.hasAmount)}`} data-cy="nutrition-unit-row">
                      <th scope="row">
                        {t(`unit.${usage.unit}`)}
                        {usage.isOptional ? <span className={styles.meta}> {t('admin.nutrition.units.optional')}</span> : null}
                      </th>
                      <td className={styles.num}>{usage.lineCount}</td>
                      <td>
                        {usage.conversion.converts ? (
                          <Tag tone="success" data-cy="nutrition-unit-ok">
                            {usage.conversion.path === null
                              ? t('admin.nutrition.units.ok')
                              : t(usage.conversion.path === 'portionPerServing' ? 'admin.nutrition.units.okPathPerServing' : 'admin.nutrition.units.okPath', {
                                  path: t(`admin.nutrition.units.path.${usage.conversion.path}`),
                                  grams: formatNumber(lang, usage.conversion.gramsPerUnit),
                                })}
                          </Tag>
                        ) : (
                          <Tag tone="missing" data-cy="nutrition-unit-failure">
                            {usage.conversion.failure === null ? t('admin.nutrition.units.failed') : t(`admin.nutrition.units.failure.${usage.conversion.failure}`)}
                          </Tag>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>

        <section className={styles.section} aria-labelledby="nutrition-recipes-title" data-cy="nutrition-recipes">
          <h3 id="nutrition-recipes-title">{t('admin.nutrition.recipes.title')}</h3>
          {data.recipes.length === 0 ? (
            <p className={styles.meta}>{t('admin.nutrition.recipes.empty')}</p>
          ) : (
            <ul className={styles.list}>
              {data.recipes.map((recipe) => (
                <li key={recipe.recipeId} data-cy="nutrition-recipe">
                  {recipe.title}
                  <span className={styles.meta}> {t('admin.nutrition.recipes.lines', { count: recipe.lines.length })}</span>
                </li>
              ))}
            </ul>
          )}
        </section>
      </>
    );
  }

  const shownName = data ? pickName(data.product.names, lang) : null;
  return (
    <aside className={styles.detail} aria-labelledby="nutrition-detail-title" data-cy="nutrition-detail">
      <div className={styles.detailHead}>
        <div>
          <h2 id="nutrition-detail-title" ref={headingRef} tabIndex={-1} data-cy="nutrition-detail-title" lang={shownName?.lang}>
            {shownName?.text ?? t('admin.nutrition.detail.title')}
          </h2>
          {data
            ? otherNames(data.product.names, lang).map((name) => (
                <p key={name.lang} className={styles.meta} lang={name.lang}>
                  {`${name.lang.toUpperCase()} \u00b7 ${name.text}`}
                </p>
              ))
            : null}
          {data ? <p className={styles.meta}>{t('admin.nutrition.usage', { count: data.product.usageCount })}</p> : null}
          {data?.reviewedTypicalPack ? (
            <p className={styles.meta} data-cy="nutrition-typical-pack">
              {t('admin.nutrition.detail.typicalPack', {
                amount: formatNumber(lang, data.reviewedTypicalPack.amount ?? null),
                unit: t(`unit.${data.reviewedTypicalPack.unit}`),
              })}
            </p>
          ) : null}
          {data?.food ? <p className={styles.meta}>{valuesLine(t, lang, data.food.food.per100G)}</p> : null}
        </div>
        <Button variant="ghost" size="sm" onClick={onClose} data-cy="nutrition-detail-close">
          {t('common.close')}
        </Button>
      </div>
      {body}
      <Modal
        open={confirmReset}
        onClose={() => {
          setConfirmReset(false);
        }}
        title={t('admin.nutrition.reset.title')}
        description={t('admin.nutrition.reset.body')}
        initialFocusRef={cancelRef}
        data-cy="nutrition-reset-dialog"
      >
        <div className={userStyles.formActions}>
          <Button ref={cancelRef} variant="ghost" onClick={() => { setConfirmReset(false); }} data-cy="nutrition-reset-cancel">
            {t('common.cancel')}
          </Button>
          <Button variant="danger" loading={reset.isPending} onClick={runReset} data-cy="nutrition-reset-confirm">
            {t('admin.nutrition.actions.reset')}
          </Button>
        </div>
      </Modal>
      <Modal
        open={deleteUnit !== null}
        onClose={() => {
          setDeleteUnit(null);
        }}
        title={t('admin.nutrition.weights.deleteTitle')}
        description={deleteUnit === null ? undefined : t('admin.nutrition.weights.deleteBody', { unit: t(`unit.${deleteUnit}`) })}
        initialFocusRef={deleteCancelRef}
        data-cy="nutrition-weight-delete-dialog"
      >
        <div className={userStyles.formActions}>
          <Button ref={deleteCancelRef} variant="ghost" onClick={() => { setDeleteUnit(null); }} data-cy="nutrition-weight-delete-cancel">
            {t('common.cancel')}
          </Button>
          <Button variant="danger" loading={deleteWeight.isPending} onClick={runDelete} data-cy="nutrition-weight-delete-confirm">
            {t('admin.nutrition.weights.delete')}
          </Button>
        </div>
      </Modal>
    </aside>
  );
}
