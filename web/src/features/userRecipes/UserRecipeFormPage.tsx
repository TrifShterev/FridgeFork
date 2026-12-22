import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import { BLOG_ARTICLE } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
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
import { ChoiceChips } from '../../ui/ChoiceChips/ChoiceChips';
import { toCourse } from '../../ui/catalogue';
import { CheckIcon, ChevronLeftIcon, PlusIcon, TrashIcon } from '../../ui/Icon/icons';
import { RecipeTicket } from '../../ui/RecipeTicket/RecipeTicket';
import { ErrorSummary } from '../../ui/ErrorSummary/ErrorSummary';
import { Input } from '../../ui/Input/Input';
import { RadioCard, RadioCardGroup } from '../../ui/RadioCard/RadioCard';
import { Select } from '../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Textarea } from '../../ui/Textarea/Textarea';
import { useIsDirty } from '../../ui/UnsavedChanges/useIsDirty';
import { useUnsavedChangesGuard } from '../../ui/UnsavedChanges/useUnsavedChangesGuard';
import { useToast } from '../../ui/Toast/toastContext';
import { CUISINE_CODES } from '../admin/cuisines';
import { AMOUNTLESS_UNITS } from '../admin/recipeForm';
import { ProductPicker } from '../products/ProductPicker';
import { fieldsOfProblem, focusField, serverSummary, urf, type SummaryItem } from './formFields';
import { RequireSignIn } from './RequireSignIn';
import {
  describeUnsupportedLanguage,
  describeUserRecipeError,
  isDailyLimit,
  isUnsupportedLanguage,
} from './userRecipeErrors';
import { isApiError } from '../../api/problem';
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
const HOW_STEPS = ['one', 'two', 'three'] as const;

function isDifficulty(value: string): value is Difficulty {
  return (DIFFICULTIES as readonly string[]).includes(value);
}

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
  const guard = useUnsavedChangesGuard(useIsDirty(form).dirty);
  // After the first failed Save the form is checked again on every change, so the errors follow what the user fixes.
  const [attempted, setAttempted] = useState(false);
  const [serverItems, setServerItems] = useState<SummaryItem[]>([]);
  const [alert, setAlert] = useState<FormAlert | null>(null);
  const alertRef = useRef<HTMLDivElement>(null);
  const summaryRef = useRef<HTMLDivElement>(null);
  const [summaryFocus, setSummaryFocus] = useState(0);
  const built = attempted ? formToRequest(form, recipe ? recipe.sourceLang : lang) : null;
  const problems: FormError[] = built !== null && 'errors' in built ? built.errors : [];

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
  // A failed submit moves focus to the error summary (its items link to the fields).
  useEffect(() => {
    if (summaryFocus > 0) summaryRef.current?.focus();
  }, [summaryFocus]);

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
      setAlert({ kind: 'error', text: describeUserRecipeError(t, lang, failure), details: [] });
      // The server's field errors go to the summary and under their fields.
      const items = isApiError(failure) ? serverSummary(failure.problem.errors) : [];
      setServerItems(items);
      if (items.length > 0) setSummaryFocus((n) => n + 1);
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
    guard.allowNavigation();
    void navigate(paths.myRecipes(lang));
  };

  const send: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    if (busy || !canEdit) return;
    setAlert(null);
    setServerItems([]);
    setAttempted(true);
    const result = formToRequest(form, writingLang);
    if ('errors' in result) {
      setSummaryFocus((n) => n + 1);
      return;
    }
    if (recipe) {
      update.mutate({ id: recipe.id, data: result.request }, { onSuccess: onSaved, onError: onFailure });
    } else {
      submit.mutate({ data: result.request }, { onSuccess: onSaved, onError: onFailure });
    }
  };

  const cuisineCodes = [...new Set([...CUISINE_CODES, ...(form.cuisine ? [form.cuisine] : [])])];
  const describeProblem = (problem: FormError): string =>
    t(`userRecipes.form.problem.${problem.key}`, {
      line: problem.line ?? 0,
      max: problem.key === 'ingredientsCount' ? LIMITS.ingredients : LIMITS.steps,
      total: LIMITS.totalText.toLocaleString(lang),
    });

  // What is wrong, for the summary and for each field (server messages stay until the next Save).
  const summaryItems: SummaryItem[] = [
    ...problems.map((problem) => ({
      key: `${problem.key}-${problem.line ?? 0}`,
      fieldId: fieldsOfProblem(problem)[0] ?? null,
      text: describeProblem(problem),
    })),
    ...serverItems,
  ];
  const fieldErrors: Record<string, string> = {};
  for (const problem of problems) {
    for (const id of fieldsOfProblem(problem)) fieldErrors[id] ??= describeProblem(problem);
  }
  for (const item of serverItems) {
    if (item.fieldId !== null) fieldErrors[item.fieldId] ??= item.text;
  }
  /** The id, plus the error text when the field has one (an Input without an error must not get an empty `error`). */
  const fieldProps = (id: string) => (fieldErrors[id] === undefined ? { id } : { id, error: fieldErrors[id] });

  // The live preview: whole minutes only, and nothing shown until the field holds a sensible number.
  const minutesValue = Number(form.minutes);
  const previewMinutes = Number.isInteger(minutesValue) && minutesValue > 0 && minutesValue <= 10080 ? minutesValue : undefined;

  const used = usage.data?.submissionsLast24Hours;
  const limit = usage.data?.dailyLimit;

  return (
    <div className={styles.page} data-cy="user-recipe-form">
      {guard.dialog}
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

      <div className={styles.editor}>
      <form className={styles.editorMain} onSubmit={send} noValidate data-cy="user-recipe-form-form">
      <ErrorSummary
        ref={summaryRef}
        title={t('userRecipes.form.problemsTitle')}
        items={summaryItems}
        onSelect={focusField}
        data-cy="user-recipe-form-problems"
      />
      <p className={styles.hint}>{t('common.requiredNote')}</p>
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
          <BlogLink article={BLOG_ARTICLE.familyRecipes} textKey="blogLinks.privateOrPublic" data-cy="user-recipe-form-blog-link" />
          <Input
            label={t('userRecipes.form.fieldTitle')}
            value={form.title}
            onChange={(event) => {
              patch({ title: event.target.value });
            }}
            maxLength={LIMITS.title}
            autoComplete="off"
            required
            {...fieldProps(urf.title)}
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
            {...fieldProps(urf.description)}
            data-cy="user-recipe-form-description"
          />
          <ChoiceChips
            label={t('userRecipes.form.course')}
            options={[
              { value: '', label: t('userRecipes.form.notSet'), 'data-cy': 'user-recipe-form-course-none' },
              ...COURSES.map((value) => ({ value, label: t(`course.${value}`), 'data-cy': `user-recipe-form-course-${value}` })),
            ]}
            value={form.course}
            onChange={(value) => {
              patch({ course: value });
            }}
            data-cy="user-recipe-form-course"
          />
          <ChoiceChips
            label={t('userRecipes.form.difficulty')}
            options={[
              { value: '', label: t('userRecipes.form.notSet'), 'data-cy': 'user-recipe-form-difficulty-none' },
              ...DIFFICULTIES.map((value) => ({ value, label: t(`difficulty.${value}`), 'data-cy': `user-recipe-form-difficulty-${value}` })),
            ]}
            value={form.difficulty}
            onChange={(value) => {
              patch({ difficulty: value });
            }}
            data-cy="user-recipe-form-difficulty"
          />
          <div className={styles.grid}>
            <Input
              label={t('userRecipes.form.servings')}
              inputMode="numeric"
              value={form.baseServings}
              onChange={(event) => {
                patch({ baseServings: event.target.value });
              }}
              required
              {...fieldProps(urf.servings)}
              data-cy="user-recipe-form-servings"
            />
            <Input
              label={t('userRecipes.form.minutes')}
              inputMode="numeric"
              value={form.minutes}
              onChange={(event) => {
                patch({ minutes: event.target.value });
              }}
              required
              {...fieldProps(urf.minutes)}
              data-cy="user-recipe-form-minutes"
            />
            <Input
              label={t('userRecipes.form.prepMinutes')}
              inputMode="numeric"
              value={form.prepMinutes}
              onChange={(event) => {
                patch({ prepMinutes: event.target.value });
              }}
              {...fieldProps(urf.prepMinutes)}
              data-cy="user-recipe-form-prep-minutes"
            />
            <Input
              label={t('userRecipes.form.cookMinutes')}
              inputMode="numeric"
              value={form.cookMinutes}
              onChange={(event) => {
                patch({ cookMinutes: event.target.value });
              }}
              {...fieldProps(urf.cookMinutes)}
              data-cy="user-recipe-form-cook-minutes"
            />
            <Input
              label={t('userRecipes.form.finalWeight')}
              hint={t('userRecipes.form.finalWeightHint')}
              inputMode="numeric"
              value={form.finalWeightGrams}
              onChange={(event) => {
                patch({ finalWeightGrams: event.target.value });
              }}
              {...fieldProps(urf.finalWeight)}
              data-cy="my-recipe-final-weight"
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
          {fieldErrors[urf.ingredients] ? (
            <p id={urf.ingredients} tabIndex={-1} className={styles.fieldError} data-cy="user-recipe-form-ingredients-error">
              {fieldErrors[urf.ingredients]}
            </p>
          ) : null}
          <ol className={styles.items}>
            {form.ingredients.map((line, index) => (
              <IngredientRow
                key={line.key}
                line={line}
                index={index}
                total={form.ingredients.length}
                errors={fieldErrors}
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
          {fieldErrors[urf.steps] ? (
            <p id={urf.steps} tabIndex={-1} className={styles.fieldError} data-cy="user-recipe-form-steps-error">
              {fieldErrors[urf.steps]}
            </p>
          ) : null}
          <ol className={styles.items}>
            {form.steps.map((step, index) => (
              <StepRow
                key={step.key}
                step={step}
                index={index}
                total={form.steps.length}
                errors={fieldErrors}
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

      <div className={styles.actions} data-cy="user-recipe-form-actions">
        <Button
          variant="primary"
          size="lg"
          type="submit"
          disabled={!canEdit}
          loading={busy}
          data-cy="user-recipe-form-submit"
        >
          {recipe ? t('userRecipes.form.saveEdit') : t('userRecipes.form.submit')}
        </Button>
        <ButtonLink to={paths.myRecipes(lang)} variant="ghost" size="lg" data-cy="user-recipe-form-cancel">
          {t('common.cancel')}
        </ButtonLink>
      </div>
      </form>

      <aside className={styles.side} aria-label={t('userRecipes.preview.label')} data-cy="user-recipe-form-aside">
        <section className={styles.previewBox} aria-labelledby="user-recipe-preview-title" data-cy="user-recipe-form-preview">
          <h2 id="user-recipe-preview-title" className={styles.sideTitle}>
            {t('userRecipes.preview.title')}
          </h2>
          <ul className={styles.previewList}>
            <RecipeTicket
              variant="preview"
              title={form.title.trim() === '' ? t('userRecipes.preview.placeholder') : form.title.trim()}
              course={toCourse(form.course)}
              {...(isDifficulty(form.difficulty) ? { difficulty: form.difficulty } : {})}
              {...(previewMinutes !== undefined ? { totalMinutes: previewMinutes } : {})}
              seed="user-recipe-preview"
              headingLevel={3}
              data-cy="user-recipe-form-preview-ticket"
            />
          </ul>
        </section>
        <section className={styles.how} aria-labelledby="user-recipe-how-title" data-cy="user-recipe-form-how">
          <h2 id="user-recipe-how-title" className={styles.sideTitle}>
            {t('userRecipes.how.title')}
          </h2>
          <ol className={styles.howList}>
            {HOW_STEPS.map((key) => (
              <li key={key} className={styles.howItem}>
                <span className={styles.howTick} aria-hidden="true">
                  <CheckIcon size={14} />
                </span>
                {t(`userRecipes.how.${key}`)}
              </li>
            ))}
          </ol>
        </section>
      </aside>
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
        aria-disabled={index === 0}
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
        aria-disabled={index === total - 1}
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
        aria-disabled={total <= 1}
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
  /** Error texts by field id. */
  errors: Readonly<Record<string, string>>;
  onChange: (changes: Partial<IngredientLine>) => void;
  onMove: (delta: number) => void;
  onRemove: () => void;
}

function IngredientRow({ line, index, total, errors, onChange, onMove, onRemove }: IngredientRowProps) {
  const { t } = useTranslation();
  const position = index + 1;
  const prefix = `user-recipe-form-ingredient-${position}`;
  const amountless = AMOUNTLESS_UNITS.has(line.unit);
  const fieldProps = (id: string) => (errors[id] === undefined ? { id } : { id, error: errors[id] });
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
        {...fieldProps(urf.product(position))}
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
              required
              {...fieldProps(urf.amount(position))}
              data-cy={`${prefix}-amount`}
            />
            <Input
              label={t('userRecipes.form.amountMax')}
              inputMode="decimal"
              value={line.amountMax}
              onChange={(event) => {
                onChange({ amountMax: event.target.value });
              }}
              {...fieldProps(urf.amountMax(position))}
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
        {...fieldProps(urf.note(position))}
        data-cy={`${prefix}-note`}
      />
    </li>
  );
}

interface StepRowProps {
  step: StepLine;
  index: number;
  total: number;
  errors: Readonly<Record<string, string>>;
  onText: (text: string) => void;
  onMove: (delta: number) => void;
  onRemove: () => void;
}

function StepRow({ step, index, total, errors, onText, onMove, onRemove }: StepRowProps) {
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
        required
        {...(errors[urf.step(position)] === undefined ? { id: urf.step(position) } : { id: urf.step(position), error: errors[urf.step(position)] })}
        data-cy={`user-recipe-form-step-${position}`}
      />
    </li>
  );
}
