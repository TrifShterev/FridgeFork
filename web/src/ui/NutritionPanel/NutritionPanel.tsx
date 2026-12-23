import { useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { NutritionDisplayValuesDto } from '../../api/generated/model/nutritionDisplayValuesDto';
import type { NutritionGramsDto } from '../../api/generated/model/nutritionGramsDto';
import type { RecipeNutritionDto } from '../../api/generated/model/recipeNutritionDto';
import { cx } from '../cx';
import { ChevronDownIcon } from '../Icon/icons';
import { formatNumber, formatPercent } from '../nutritionFormat';
import { Tag } from '../Tag/Tag';
import { useIsPhone } from '../useIsPhone';
import { VisuallyHidden } from '../VisuallyHidden/VisuallyHidden';
import { creditsFor, macroShares, NUTRIENTS, nutrientOf, scaleValues, type NutrientKey } from './nutritionMath';
import styles from './NutritionPanel.module.css';

type Scope = 'perServing' | 'wholeRecipe' | 'per100g';
const SCOPES: readonly Scope[] = ['perServing', 'wholeRecipe', 'per100g'];
/** data-cy suffix of each scope (kebab-case). */
const SCOPE_CY: Record<Scope, string> = { perServing: 'per-serving', wholeRecipe: 'whole-recipe', per100g: 'per-100g' };
/** Required lines named in "Doesn't include" before "and N more". */
const MAX_LISTED = 4;

export interface NutritionPanelProps {
  nutrition: RecipeNutritionDto;
  /** The page language, for number formatting. */
  lang: string;
  /** The servings the stepper shows. "Whole recipe" follows it. */
  shownServings: number;
  className?: string;
}

function isGrams(value: number | NutritionGramsDto | null): value is NutritionGramsDto {
  return typeof value === 'object' && value !== null;
}

/**
 * The recipe page's nutrition block: kcal headline, scope switch, breakdown table with a macro-share bar, status
 * notes and the "How we calculate" disclosure with source credits. Everything is plain text. The caller renders it
 * only when the API sent `nutrition`.
 */
export function NutritionPanel({ nutrition, lang, shownServings, className }: NutritionPanelProps) {
  const { t } = useTranslation();
  const ids = { title: useId(), body: useId(), method: useId(), hint: useId() };
  const phone = useIsPhone();
  const [scope, setScope] = useState<Scope>('perServing');
  // null = the visitor has not touched it: open on desktop, collapsed on a phone.
  const [breakdownOpen, setBreakdownOpen] = useState<boolean | null>(null);
  const [methodOpen, setMethodOpen] = useState(false);

  const hasPer100 = nutrition.per100G !== null;
  const activeScope: Scope = scope === 'per100g' && !hasPer100 ? 'perServing' : scope;
  const open = breakdownOpen ?? !phone;

  // Whole recipe: the API's values once they match the stepper; until then per serving times servings.
  const wholeValues: NutritionDisplayValuesDto =
    nutrition.wholeRecipeServings === shownServings ? nutrition.wholeRecipe : scaleValues(nutrition.perServing, shownServings);
  const values: NutritionDisplayValuesDto =
    activeScope === 'perServing' ? nutrition.perServing : activeScope === 'wholeRecipe' ? wholeValues : (nutrition.per100G ?? nutrition.perServing);

  // Per 100 g worked out from an estimated finished weight (an entered weight reads like any other value).
  const estimatedPer100 = activeScope === 'per100g' && nutrition.per100GSource === 'estimated';
  const approximate = estimatedPer100 || nutrition.status !== 'high';
  const kcal = values.energyKcal;
  const shares = macroShares(values);
  const credits = creditsFor(nutrition.sources);

  const gramsText = (grams: NutritionGramsDto) =>
    grams.isBelowHalf ? t('nutrition.belowHalf', { value: formatNumber(lang, 0.5) }) : t('nutrition.grams', { value: formatNumber(lang, grams.value) });

  const caption =
    activeScope === 'perServing'
      ? t('nutrition.caption.perServing')
      : activeScope === 'wholeRecipe'
        ? t('nutrition.caption.wholeRecipe', { count: shownServings })
        : estimatedPer100
          ? t('nutrition.caption.per100gEstimated')
          : t('nutrition.caption.per100g');
  // The "≈" of an estimated table value is visual only: the caption already says "estimated".
  const estimateMark = estimatedPer100 ? <span aria-hidden="true">≈ </span> : null;

  const listed = nutrition.excluded.slice(0, MAX_LISTED).map((line) => line.name);
  const unlisted = Math.max(nutrition.excludedCount, nutrition.excluded.length) - listed.length;
  const excludedText = listed.join(', ') + (unlisted > 0 ? t('nutrition.andMore', { count: unlisted }) : '');

  return (
    <section className={cx(styles.panel, className)} aria-labelledby={ids.title} data-cy="nutrition-panel">
      <h2 id={ids.title} className={styles.title} data-cy="nutrition-title">
        {t('nutrition.title')}
      </h2>

      <div className={styles.headline} data-cy="nutrition-headline">
        <p className={styles.kcal} data-cy="nutrition-kcal">
          {kcal === null ? (
            <>
              <span aria-hidden="true">—</span>
              <VisuallyHidden>{t('nutrition.notAvailable')}</VisuallyHidden>
            </>
          ) : (
            <>
              {approximate ? (
                <>
                  <span aria-hidden="true">≈ </span>
                  <VisuallyHidden>{t('nutrition.approximately')} </VisuallyHidden>
                </>
              ) : null}
              {t('nutrition.kcalValue', { value: formatNumber(lang, kcal) })}
            </>
          )}
        </p>
        <p className={styles.caption} data-cy="nutrition-caption">
          {caption}
        </p>
        {estimatedPer100 ? (
          <Tag tone="notice" data-cy="nutrition-per100g-estimated">
            {t('nutrition.per100gEstimated')}
          </Tag>
        ) : null}
      </div>

      <fieldset className={styles.scope} data-cy="nutrition-scope">
        <legend className={styles.legend}>{t('nutrition.scopeLabel')}</legend>
        {SCOPES.map((option) => {
          const disabled = option === 'per100g' && !hasPer100;
          return (
            <label key={option} className={cx(styles.scopeOption, disabled && styles.scopeDisabled)}>
              <input
                type="radio"
                name={`${ids.title}-scope`}
                className={styles.scopeInput}
                value={option}
                checked={activeScope === option}
                disabled={disabled}
                aria-describedby={disabled ? ids.hint : undefined}
                onChange={() => {
                  setScope(option);
                }}
                data-cy={`nutrition-scope-${SCOPE_CY[option]}`}
              />
              <span className={styles.scopeText}>{t(`nutrition.scope.${option}`)}</span>
            </label>
          );
        })}
      </fieldset>
      {!hasPer100 ? (
        <p id={ids.hint} className={styles.hint} data-cy="nutrition-per-100g-hint">
          {t('nutrition.per100gHint')}
        </p>
      ) : null}

      {estimatedPer100 ? (
        <p className={styles.hint} data-cy="nutrition-per100g-hint">
          {t('nutrition.per100gEstimatedHint')}
        </p>
      ) : null}

      <div className={styles.notes} data-cy="nutrition-status">
        {nutrition.status === 'medium' ? (
          <p className={styles.note} data-cy="nutrition-status-estimated">
            {t('nutrition.statusEstimated')}
          </p>
        ) : null}
        {nutrition.status === 'low' ? (
          <p className={styles.note} data-cy="nutrition-status-partial">
            {t('nutrition.statusPartial')}
          </p>
        ) : null}
        {excludedText ? (
          <p className={styles.note} data-cy="nutrition-excluded">
            {t('nutrition.excluded', { items: excludedText })}
          </p>
        ) : null}
        {nutrition.optionalExcluded.length > 0 ? (
          <p className={styles.note} data-cy="nutrition-optional-excluded">
            {t('nutrition.optionalExcluded')}
          </p>
        ) : null}
      </div>

      <button
        type="button"
        className={styles.disclosure}
        aria-expanded={open}
        aria-controls={ids.body}
        onClick={() => {
          setBreakdownOpen(!open);
        }}
        data-cy="nutrition-toggle"
      >
        {open ? t('nutrition.hideBreakdown') : t('nutrition.showBreakdown')}
        <ChevronDownIcon className={cx(styles.chevron, open && styles.chevronOpen)} />
      </button>
      <div id={ids.body} hidden={!open} className={styles.breakdown} data-cy="nutrition-breakdown">
        <table className={styles.table} data-cy="nutrition-table">
          <caption className={styles.tableCaption}>{caption}</caption>
          <thead>
            <tr>
              <th scope="col" className={styles.th}>
                {t('nutrition.columnNutrient')}
              </th>
              <th scope="col" className={cx(styles.th, styles.amountHead)}>
                {t('nutrition.columnAmount')}
              </th>
            </tr>
          </thead>
          <tbody>
            {NUTRIENTS.map((key: NutrientKey) => {
              const value = nutrientOf(values, key);
              return (
                <tr key={key} data-cy={`nutrition-row-${key}`}>
                  <th scope="row" className={styles.rowHead}>
                    {t(`nutrition.nutrient.${key}`)}
                  </th>
                  <td className={styles.amount} data-cy={`nutrition-value-${key}`}>
                    {value === null ? (
                      <>
                        <span aria-hidden="true">—</span>
                        <VisuallyHidden>{t('nutrition.notAvailable')}</VisuallyHidden>
                      </>
                    ) : isGrams(value) ? (
                      <>
                        {/* "≈ < 0.5 g" would be noise. */}
                        {value.isBelowHalf ? null : estimateMark}
                        {gramsText(value)}
                      </>
                    ) : (
                      <>
                        {estimateMark}
                        {t('nutrition.kcalValue', { value: formatNumber(lang, value) })}
                      </>
                    )}
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>

        {shares ? (
          <div className={styles.macros} data-cy="nutrition-macros">
            <p className={styles.macrosTitle}>{t('nutrition.macroShare')}</p>
            <svg
              className={styles.bar}
              viewBox="0 0 100 1"
              preserveAspectRatio="none"
              role="img"
              aria-label={t('nutrition.macroSummary', {
                protein: formatPercent(lang, shares.protein),
                carbohydrate: formatPercent(lang, shares.carbohydrate),
                fat: formatPercent(lang, shares.fat),
              })}
              data-cy="nutrition-macro-bar"
            >
              <rect className={styles.segProtein} x="0" y="0" width={shares.protein * 100} height="1" />
              <rect className={styles.segCarb} x={shares.protein * 100} y="0" width={shares.carbohydrate * 100} height="1" />
              <rect className={styles.segFat} x={(shares.protein + shares.carbohydrate) * 100} y="0" width={shares.fat * 100} height="1" />
            </svg>
            <ul className={styles.legendList} aria-hidden="true">
              <li className={styles.legendItem}>
                <span className={cx(styles.swatch, styles.segProtein)} />
                {t('nutrition.nutrient.protein')} {formatPercent(lang, shares.protein)}
              </li>
              <li className={styles.legendItem}>
                <span className={cx(styles.swatch, styles.segCarb)} />
                {t('nutrition.nutrient.carbohydrate')} {formatPercent(lang, shares.carbohydrate)}
              </li>
              <li className={styles.legendItem}>
                <span className={cx(styles.swatch, styles.segFat)} />
                {t('nutrition.nutrient.fat')} {formatPercent(lang, shares.fat)}
              </li>
            </ul>
          </div>
        ) : null}
      </div>

      <button
        type="button"
        className={styles.disclosure}
        aria-expanded={methodOpen}
        aria-controls={ids.method}
        onClick={() => {
          setMethodOpen(!methodOpen);
        }}
        data-cy="nutrition-method-toggle"
      >
        {t('nutrition.methodTitle')}
        <ChevronDownIcon className={cx(styles.chevron, methodOpen && styles.chevronOpen)} />
      </button>
      <div id={ids.method} hidden={!methodOpen} className={styles.method} data-cy="nutrition-method">
        <p>{t('nutrition.methodBody')}</p>
        <p>{t('nutrition.disclaimer')}</p>
        {credits.length > 0 ? (
          <>
            <p className={styles.sourcesTitle}>{t('nutrition.sourcesTitle')}</p>
            <ul className={styles.sources} data-cy="nutrition-sources">
              {credits.map((credit) => (
                <li key={credit} data-cy={`nutrition-source-${credit}`}>
                  {t(`nutrition.sources.${credit}`)}
                </li>
              ))}
            </ul>
          </>
        ) : null}
      </div>
    </section>
  );
}
