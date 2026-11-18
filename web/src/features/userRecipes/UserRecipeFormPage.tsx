import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams } from 'react-router';
import {
  getGetMyRecipeQueryKey,
  getListMyRecipesQueryKey,
  useGetMyRecipe,
  useListMyRecipes,
  useSubmitMyRecipe,
  useUpdateMyRecipe,
} from '../../api/generated/endpoints/me/me';
import { Course } from '../../api/generated/model/course';
import { Difficulty } from '../../api/generated/model/difficulty';
import type { Language } from '../../api/generated/model/language';
import type { MyRecipeDto } from '../../api/generated/model/myRecipeDto';
import { Unit } from '../../api/generated/model/unit';
import { Visibility } from '../../api/generated/model/visibility';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { cuisineName } from '../../lib/cuisine';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { ChevronLeftIcon, PlusIcon, TrashIcon } from '../../ui/Icon/icons';
import { Input } from '../../ui/Input/Input';
import { RadioCard, RadioCardGroup } from '../../ui/RadioCard/RadioCard';
import { Select } from '../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Textarea } from '../../ui/Textarea/Textarea';
import { useToast } from '../../ui/Toast/toastContext';
import { CUISINE_CODES } from '../admin/cuisines';
import { AMOUNTLESS_UNITS } from '../admin/recipeForm';
import { ProductPicker } from '../products/ProductPicker';
import { RequireSignIn } from './RequireSignIn';
import {
  describeUnsupportedLanguage,
  describeUserRecipeError,
  isDailyLimit,
  isUnsupportedLanguage,
  validationMessages,
} from './userRecipeErrors';
import {
  emptyForm,
  emptyIngredient,
  emptyStep,
  formToRequest,
  LIMITS,
  recipeToForm,
  type FormError,
  type IngredientLine,
  type StepLine,
  type UserRecipeFormState,
} from './userRecipeForm';
import styles from './UserRecipes.module.css';

const COURSES = Object.values(Course);
const DIFFICULTIES = Object.values(Difficulty);
const UNITS = Object.values(Unit);

/** Moves one item to another index without mutating the list. */
function moveItem<T>(items: readonly T[], from: number, to: number): T[] {
  if (to < 0 || to >= items.length) return [...items];
  const next = [...items];
  const [moved] = next.splice(from, 1);
  if (moved !== undefined) next.splice(to, 0, moved);
  return next;
}

interface FormAlert {
  kind: 'unsupported-language' | 'limit' | 'error';
  text: string;
  details: string[];
}

/** Submit (`/:lang/my-recipes/new`) and edit (`/:lang/my-recipes/:id/edit`) page for one of the user's recipes. */
export function UserRecipeFormPage() {
  const { id } = useParams();
  return <RequireSignIn>{id === undefined ? <RecipeForm recipe={null} etag="" /> : <EditRecipe key={id} id={id} />}</RequireSignIn>;
}

function EditRecipe({ id }: { id: string }) {
  const { t } = useTranslation();
  const query = useGetMyRecipe(id, { query: { staleTime: 0 } });

  if (query.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} className={styles.page} data-cy="user-recipe-form-loading">
        <Skeleton shape="heading" width="md" />
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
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
  // The form keeps the author's typing; only the version (etag) follows the server, so a stale edit can be retried.
  return <RecipeForm recipe={query.data} etag={query.data.etag} />;
}

interface RecipeFormProps {
  /** The recipe being edited, or null for a new one. */
  recipe: MyRecipeDto | null;
  etag: string;
}

function RecipeForm({ recipe, etag }: RecipeFormProps) {
  const { t, i18n } = useTranslation();
  const lang = useLanguage();
  const navigate = useNavigate();
  const toast = useToast();
  const queryClient = useQueryClient();
  const [form, setForm] = useState<UserRecipeFormState>(() => (recipe ? recipeToForm(recipe) : emptyForm()));
  const [problems, setProblems] = useState<FormError[]>([]);
  const [alert, setAlert] = useState<FormAlert | null>(null);
  const alertRef = useRef<HTMLDivElement>(null);
  const problemsRef = useRef<HTMLDivElement>(null);

  const usage = useListMyRecipes({ query: { staleTime: 0 } });
  const submit = useSubmitMyRecipe();
  const update = useUpdateMyRecipe({ request: { headers: { 'If-Match': etag } } });
  const busy = submit.isPending || update.isPending;

  // New recipes are written in the UI language; an edit keeps the language the recipe was written in.
  const writingLang: Language = recipe ? recipe.sourceLang : lang;
  const canEdit = recipe === null || recipe.canEdit;

  useEffect(() => {
    if (alert) alertRef.current?.focus();
  }, [alert]);
  useEffect(() => {
    if (problems.length > 0) problemsRef.current?.focus();
  }, [problems]);

  const patch = (changes: Partial<UserRecipeFormState>) => {
    setForm((previous) => ({ ...previous, ...changes }));
  };
  const patchIngredient = (index: number, changes: Partial<IngredientLine>) => {
    setForm((previous) => ({
      ...previous,
      ingredients: previous.ingredients.map((line, position) => (position === index ? { ...line, ...changes } : line)),
    }));
  };
  const patchStep = (index: number, text: string) => {
    setForm((previous) => ({
      ...previous,
      steps: previous.steps.map((step, position) => (position === index ? { ...step, text } : step)),
    }));
  };

  const refreshLists = () => {
    void queryClient.invalidateQueries({ queryKey: getListMyRecipesQueryKey() });
  };

  const onFailure = (failure: unknown) => {
    refreshLists();
    if (recipe) void queryClient.invalidateQueries({ queryKey: getGetMyRecipeQueryKey(recipe.id) });
    if (isUnsupportedLanguage(failure)) {
      setAlert({ kind: 'unsupported-language', text: describeUnsupportedLanguage(t, lang, failure), details: [] });
    } else if (isDailyLimit(failure)) {
      setAlert({ kind: 'limit', text: describeUserRecipeError(t, lang, failure), details: [] });
    } else {
      setAlert({ kind: 'error', text: describeUserRecipeError(t, lang, failure), details: validationMessages(failure) });
    }
  };

  const onSaved = (saved: MyRecipeDto) => {
    queryClient.setQueryData(getGetMyRecipeQueryKey(saved.id), saved);
    refreshLists();
    const key = saved.translationMissing
      ? 'userRecipes.toast.savedTranslationMissing'
      : recipe
        ? 'userRecipes.toast.updated'
        : 'userRecipes.toast.submitted';
    toast.show({
      message: t(key),
      tone: saved.translationMissing ? 'info' : 'success',
      durationMs: 8000,
      'data-cy': 'user-recipe-form-toast',
    });
    void navigate(paths.myRecipes(lang));
  };

  const send = () => {
    setAlert(null);
    const built = formToRequest(form, writingLang);
    if ('errors' in built) {
      setProblems(built.errors);
      return;
    }
    setProblems([]);
    if (recipe) {
      update.mutate({ id: recipe.id, data: built.request }, { onSuccess: onSaved, onError: onFailure });
    } else {
      submit.mutate({ data: built.request }, { onSuccess: onSaved, onError: onFailure });
    }
  };

  const cuisineCodes = [...new Set([...CUISINE_CODES, ...(form.cuisine ? [form.cuisine] : [])])];
  const describeProblem = (problem: FormError): string =>
    t(`userRecipes.form.problem.${problem.key}`, {
      line: problem.line ?? 0,
      max: problem.key === 'ingredientsCount' ? LIMITS.ingredients : LIMITS.steps,
      total: LIMITS.totalText.toLocaleString(lang),
    });

  const used = usage.data?.submissionsLast24Hours;
  const limit = usage.data?.dailyLimit;

  return (
    <div className={styles.page} data-cy="user-recipe-form">
      <Link to={paths.myRecipes(lang)} className={styles.back} data-cy="user-recipe-form-back">
        <ChevronLeftIcon />
        {t('userRecipes.form.back')}
      </Link>
      <div className={styles.headText}>
        <h1 className={styles.title} data-cy="user-recipe-form-heading">
          {recipe ? t('userRecipes.form.editTitle') : t('userRecipes.form.newTitle')}
        </h1>
        <p className={styles.lead} data-cy="user-recipe-form-writing-in">
          {t('userRecipes.form.writingIn', { language: t(`language.${writingLang}`) })}
        </p>
        <p className={styles.hint}>{t('userRecipes.form.reviewHint')}</p>
        {used !== undefined && limit !== undefined ? (
          <p className={styles.usage} data-cy="user-recipe-form-usage">
            {t('userRecipes.usage', { used, limit })}
          </p>
        ) : null}
      </div>

      {alert ? (
        <div ref={alertRef} tabIndex={-1} className={styles.bannerError} role="alert" data-cy={`user-recipe-form-${alert.kind}`}>
          <p>{alert.text}</p>
          {alert.details.length > 0 ? (
            <ul className={styles.problemList}>
              {alert.details.map((detail) => (
                <li key={detail}>{detail}</li>
              ))}
            </ul>
          ) : null}
        </div>
      ) : null}

      {canEdit ? null : (
        <p className={styles.bannerInfo} role="status" data-cy="user-recipe-form-readonly">
          {t('userRecipes.form.readonly')}
        </p>
      )}

      <fieldset className={styles.formBody} disabled={!canEdit || busy}>
        <section className={styles.section} aria-label={t('userRecipes.form.details')} data-cy="user-recipe-form-details">
          <h2 className={styles.sectionTitle}>{t('userRecipes.form.details')}</h2>
          <RadioCardGroup
            legend={t('userRecipes.form.visibility.legend')}
            name="user-recipe-visibility"
            value={form.visibility}
            onChange={(value) => {
              patch({ visibility: value === Visibility.public ? Visibility.public : Visibility.private });
            }}
            className={styles.visibility}
            data-cy="user-recipe-form-visibility"
          >
            <RadioCard
              value={Visibility.private}
              title={t('userRecipes.form.visibility.private')}
              description={t('userRecipes.form.visibility.privateHint')}
              data-cy="user-recipe-form-visibility-private"
            />
            <RadioCard
              value={Visibility.public}
              title={t('userRecipes.form.visibility.public')}
              description={t('userRecipes.form.visibility.publicHint')}
              data-cy="user-recipe-form-visibility-public"
            />
          </RadioCardGroup>
          <Input
            label={t('userRecipes.form.fieldTitle')}
            value={form.title}
            onChange={(event) => {
              patch({ title: event.target.value });
            }}
            maxLength={LIMITS.title}
            autoComplete="off"
            data-cy="user-recipe-form-title"
          />
          <Textarea
            label={t('userRecipes.form.fieldDescription')}
            hint={t('userRecipes.form.optional')}
            value={form.description}
            onChange={(event) => {
              patch({ description: event.target.value });
            }}
            maxLength={LIMITS.description}
            rows={3}
            data-cy="user-recipe-form-description"
          />
          <div className={styles.grid}>
            <Input
              label={t('userRecipes.form.servings')}
              inputMode="numeric"
              value={form.baseServings}
              onChange={(event) => {
                patch({ baseServings: event.target.value });
              }}
              data-cy="user-recipe-form-servings"
            />
            <Input
              label={t('userRecipes.form.minutes')}
              inputMode="numeric"
              value={form.minutes}
              onChange={(event) => {
                patch({ minutes: event.target.value });
              }}
              data-cy="user-recipe-form-minutes"
            />
            <Input
              label={t('userRecipes.form.prepMinutes')}
              inputMode="numeric"
              value={form.prepMinutes}
              onChange={(event) => {
                patch({ prepMinutes: event.target.value });
              }}
              data-cy="user-recipe-form-prep-minutes"
            />
            <Input
              label={t('userRecipes.form.cookMinutes')}
              inputMode="numeric"
              value={form.cookMinutes}
              onChange={(event) => {
                patch({ cookMinutes: event.target.value });
              }}
              data-cy="user-recipe-form-cook-minutes"
            />
            <Select
              label={t('userRecipes.form.difficulty')}
              value={form.difficulty}
              options={[
                { value: '', label: t('userRecipes.form.choose') },
                ...DIFFICULTIES.map((value) => ({ value, label: t(`difficulty.${value}`) })),
              ]}
              onChange={(event) => {
                patch({ difficulty: event.target.value });
              }}
              data-cy="user-recipe-form-difficulty"
            />
            <Select
              label={t('userRecipes.form.course')}
              value={form.course}
              options={[
                { value: '', label: t('userRecipes.form.choose') },
                ...COURSES.map((value) => ({ value, label: t(`course.${value}`) })),
              ]}
              onChange={(event) => {
                patch({ course: event.target.value });
              }}
              data-cy="user-recipe-form-course"
            />
            <Select
              label={t('userRecipes.form.cuisine')}
              value={form.cuisine}
              options={[
                { value: '', label: t('userRecipes.form.choose') },
                ...cuisineCodes.map((value) => ({ value, label: cuisineName(i18n, t, value) })),
              ]}
              onChange={(event) => {
                patch({ cuisine: event.target.value });
              }}
              data-cy="user-recipe-form-cuisine"
            />
          </div>
        </section>

        <section className={styles.section} aria-label={t('userRecipes.form.ingredients')} data-cy="user-recipe-form-ingredients">
          <h2 className={styles.sectionTitle}>{t('userRecipes.form.ingredients')}</h2>
          <ol className={styles.items}>
            {form.ingredients.map((line, index) => (
              <IngredientRow
                key={line.key}
                line={line}
                index={index}
                total={form.ingredients.length}
                onChange={(changes) => {
                  patchIngredient(index, changes);
                }}
                onMove={(delta) => {
                  setForm((previous) => ({ ...previous, ingredients: moveItem(previous.ingredients, index, index + delta) }));
                }}
                onRemove={() => {
                  setForm((previous) => ({
                    ...previous,
                    ingredients: previous.ingredients.filter((_, position) => position !== index),
                  }));
                }}
              />
            ))}
          </ol>
          <div>
            <Button
              variant="outline"
              size="md"
              iconStart={<PlusIcon />}
              disabled={form.ingredients.length >= LIMITS.ingredients}
              onClick={() => {
                setForm((previous) => ({ ...previous, ingredients: [...previous.ingredients, emptyIngredient()] }));
              }}
              data-cy="user-recipe-form-ingredient-add"
            >
              {t('userRecipes.form.addIngredient')}
            </Button>
          </div>
        </section>

        <section className={styles.section} aria-label={t('userRecipes.form.steps')} data-cy="user-recipe-form-steps">
          <h2 className={styles.sectionTitle}>{t('userRecipes.form.steps')}</h2>
          <ol className={styles.items}>
            {form.steps.map((step, index) => (
              <StepRow
                key={step.key}
                step={step}
                index={index}
                total={form.steps.length}
                onText={(text) => {
                  patchStep(index, text);
                }}
                onMove={(delta) => {
                  setForm((previous) => ({ ...previous, steps: moveItem(previous.steps, index, index + delta) }));
                }}
                onRemove={() => {
                  setForm((previous) => ({
                    ...previous,
                    steps: previous.steps.filter((_, position) => position !== index),
                  }));
                }}
              />
            ))}
          </ol>
          <div>
            <Button
              variant="outline"
              size="md"
              iconStart={<PlusIcon />}
              disabled={form.steps.length >= LIMITS.steps}
              onClick={() => {
                setForm((previous) => ({ ...previous, steps: [...previous.steps, emptyStep()] }));
              }}
              data-cy="user-recipe-form-step-add"
            >
              {t('userRecipes.form.addStep')}
            </Button>
          </div>
        </section>
      </fieldset>

      {problems.length > 0 ? (
        <div ref={problemsRef} tabIndex={-1} className={styles.bannerError} role="alert" data-cy="user-recipe-form-problems">
          <p>{t('userRecipes.form.problemsTitle')}</p>
          <ul className={styles.problemList}>
            {problems.map((problem) => (
              <li key={`${problem.key}-${problem.line ?? 0}`} data-cy="user-recipe-form-problem">
                {describeProblem(problem)}
              </li>
            ))}
          </ul>
        </div>
      ) : null}

      <div className={styles.actions}>
        <Button
          variant="primary"
          size="lg"
          disabled={!canEdit || busy}
          loading={busy}
          onClick={send}
          data-cy="user-recipe-form-submit"
        >
          {recipe ? t('userRecipes.form.saveEdit') : t('userRecipes.form.submit')}
        </Button>
        <ButtonLink to={paths.myRecipes(lang)} variant="ghost" size="lg" data-cy="user-recipe-form-cancel">
          {t('common.cancel')}
        </ButtonLink>
      </div>
    </div>
  );
}

interface ReorderControlsProps {
  prefix: string;
  index: number;
  total: number;
  label: string;
  onMove: (delta: number) => void;
  onRemove: () => void;
}

function ReorderControls({ prefix, index, total, label, onMove, onRemove }: ReorderControlsProps) {
  const { t } = useTranslation();
  const position = index + 1;
  return (
    <div className={styles.lineActions}>
      <Button
        variant="outline"
        size="sm"
        disabled={index === 0}
        aria-label={t('userRecipes.form.moveUp', { label })}
        onClick={() => {
          onMove(-1);
        }}
        data-cy={`${prefix}-${position}-up`}
      >
        {t('userRecipes.form.up')}
      </Button>
      <Button
        variant="outline"
        size="sm"
        disabled={index === total - 1}
        aria-label={t('userRecipes.form.moveDown', { label })}
        onClick={() => {
          onMove(1);
        }}
        data-cy={`${prefix}-${position}-down`}
      >
        {t('userRecipes.form.down')}
      </Button>
      <Button
        variant="ghost"
        size="sm"
        iconStart={<TrashIcon />}
        disabled={total <= 1}
        aria-label={t('userRecipes.form.remove', { label })}
        onClick={onRemove}
        data-cy={`${prefix}-${position}-remove`}
      >
        {t('userRecipes.form.removeShort')}
      </Button>
    </div>
  );
}

interface IngredientRowProps {
  line: IngredientLine;
  index: number;
  total: number;
  onChange: (changes: Partial<IngredientLine>) => void;
  onMove: (delta: number) => void;
  onRemove: () => void;
}

function IngredientRow({ line, index, total, onChange, onMove, onRemove }: IngredientRowProps) {
  const { t } = useTranslation();
  const position = index + 1;
  const prefix = `user-recipe-form-ingredient-${position}`;
  const amountless = AMOUNTLESS_UNITS.has(line.unit);
  return (
    <li className={styles.item} data-cy="user-recipe-form-ingredient">
      <div className={styles.itemHead}>
        <span className={styles.itemNumber}>{position}</span>
        <ReorderControls
          prefix="user-recipe-form-ingredient"
          index={index}
          total={total}
          label={t('userRecipes.form.ingredientLabel', { position })}
          onMove={onMove}
          onRemove={onRemove}
        />
      </div>
      <ProductPicker
        dataCyPrefix={prefix}
        position={position}
        productName={line.productName}
        onPick={(product) => {
          onChange({ productId: product.id, productName: product.name });
        }}
      />
      <div className={styles.grid}>
        <Select
          label={t('userRecipes.form.unit')}
          value={line.unit}
          options={UNITS.map((value) => ({ value, label: t(`unit.${value}`) }))}
          onChange={(event) => {
            const unit = UNITS.find((value) => value === event.target.value);
            if (unit) onChange({ unit });
          }}
          data-cy={`${prefix}-unit`}
        />
        {amountless ? null : (
          <>
            <Input
              label={t('userRecipes.form.amount')}
              inputMode="decimal"
              value={line.amount}
              onChange={(event) => {
                onChange({ amount: event.target.value });
              }}
              data-cy={`${prefix}-amount`}
            />
            <Input
              label={t('userRecipes.form.amountMax')}
              inputMode="decimal"
              value={line.amountMax}
              onChange={(event) => {
                onChange({ amountMax: event.target.value });
              }}
              data-cy={`${prefix}-amount-max`}
            />
          </>
        )}
      </div>
      <label className={styles.checkboxRow}>
        <input
          type="checkbox"
          checked={line.isOptional}
          onChange={(event) => {
            onChange({ isOptional: event.target.checked });
          }}
          data-cy={`${prefix}-optional`}
        />
        <span>{t('userRecipes.form.optionalIngredient')}</span>
      </label>
      <Input
        label={t('userRecipes.form.note')}
        value={line.note}
        onChange={(event) => {
          onChange({ note: event.target.value });
        }}
        maxLength={LIMITS.note}
        data-cy={`${prefix}-note`}
      />
    </li>
  );
}

interface StepRowProps {
  step: StepLine;
  index: number;
  total: number;
  onText: (text: string) => void;
  onMove: (delta: number) => void;
  onRemove: () => void;
}

function StepRow({ step, index, total, onText, onMove, onRemove }: StepRowProps) {
  const { t } = useTranslation();
  const position = index + 1;
  return (
    <li className={styles.item} data-cy="user-recipe-form-step">
      <div className={styles.itemHead}>
        <span className={styles.itemNumber}>{position}</span>
        <ReorderControls
          prefix="user-recipe-form-step"
          index={index}
          total={total}
          label={t('userRecipes.form.stepLabel', { position })}
          onMove={onMove}
          onRemove={onRemove}
        />
      </div>
      <Textarea
        label={t('userRecipes.form.stepText', { position })}
        value={step.text}
        onChange={(event) => {
          onText(event.target.value);
        }}
        maxLength={LIMITS.step}
        rows={4}
        data-cy={`user-recipe-form-step-${position}`}
      />
    </li>
  );
}
