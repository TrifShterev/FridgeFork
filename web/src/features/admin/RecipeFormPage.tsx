import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState, type ReactNode, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useLocation, useNavigate, useParams, useSearchParams } from 'react-router';
import {
  getGetAdminRecipeQueryKey,
  useCreateAdminRecipe,
  useDeleteAdminRecipe,
  useGetAdminRecipe,
  useRestoreAdminRecipe,
  useUpdateAdminRecipe,
} from '../../api/generated/endpoints/admin/admin';
import type { AdminRecipeResponse } from '../../api/generated/model/adminRecipeResponse';
import { Course } from '../../api/generated/model/course';
import { Difficulty } from '../../api/generated/model/difficulty';
import { Origin } from '../../api/generated/model/origin';
import { Unit } from '../../api/generated/model/unit';
import { Visibility } from '../../api/generated/model/visibility';
import { isApiError } from '../../api/problem';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { cuisineName } from '../../lib/cuisine';
import { useIsDirty } from '../../ui/UnsavedChanges/useIsDirty';
import { useUnsavedChangesGuard } from '../../ui/UnsavedChanges/useUnsavedChangesGuard';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { ChevronLeftIcon, PlusIcon, TrashIcon } from '../../ui/Icon/icons';
import { ErrorSummary } from '../../ui/ErrorSummary/ErrorSummary';
import { Input } from '../../ui/Input/Input';
import { Modal } from '../../ui/Modal/Modal';
import { Select } from '../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Tag } from '../../ui/Tag/Tag';
import { Textarea } from '../../ui/Textarea/Textarea';
import { useCapabilities } from '../auth/session';
import { RecipeNutritionSection } from './RecipeNutritionSection';
import { RecipePhotoSection } from './RecipePhotoSection';
import { ProductPicker } from '../products/ProductPicker';
import { focusField, type SummaryItem } from '../userRecipes/formFields';
import { adminServerSummary, arf, fieldsOfProblem } from './adminFormFields';
import styles from './Admin.module.css';
import recipeStyles from './AdminRecipes.module.css';
import { describeAdminError } from './adminErrors';
import { CUISINE_CODES } from './cuisines';
import {
  AMOUNTLESS_UNITS,
  emptyIngredient,
  emptyRecipeForm,
  emptyStep,
  FORM_LANGUAGES,
  formToRequest,
  LIMITS,
  MAX_ITEMS,
  recipeToForm,
  type FormError,
  type FormLanguage,
  type IngredientForm,
  type RecipeFormState,
  type StepForm,
  type TranslationForm,
} from './recipeForm';

const COURSES = Object.values(Course);
const DIFFICULTIES = Object.values(Difficulty);
const UNITS = Object.values(Unit);
const WRITABLE_VISIBILITY = [Visibility.private, Visibility.public] as const;

interface Notice {
  tone: 'success' | 'error' | 'info';
  text: string;
}

interface LocationState {
  created?: boolean;
}

/** Moves one item to another index without mutating the list. */
function moveItem<T>(items: readonly T[], from: number, to: number): T[] {
  if (to < 0 || to >= items.length) return [...items];
  const next = [...items];
  const [moved] = next.splice(from, 1);
  if (moved !== undefined) next.splice(to, 0, moved);
  return next;
}

/** Create (`/admin/recipes/new`) and edit (`/admin/recipes/:id`) page for one recipe. */
export function RecipeFormPage() {
  const { id } = useParams();
  if (id === undefined) return <NewRecipe />;
  return <EditRecipe key={id} id={id} />;
}

function NewRecipe() {
  const [notice, setNotice] = useState<Notice | null>(null);
  return <RecipeForm recipe={null} notice={notice} onNotice={setNotice} />;
}

function EditRecipe({ id }: { id: string }) {
  const { t } = useTranslation();
  const location = useLocation();
  const recipeQuery = useGetAdminRecipe(id, { query: { staleTime: 0 } });
  // The form restarts from the server only when the etag changes through a text save, delete, restore or refetch.
  // A photo save also changes the etag, but must not wipe unsaved text edits, so its new etag keeps the form's key.
  const [photoEtags, setPhotoEtags] = useState<readonly string[]>([]);
  const [formKey, setFormKey] = useState<string | null>(null);
  const [seenEtag, setSeenEtag] = useState<string | null>(null);
  const currentEtag = recipeQuery.data?.etag ?? null;
  if (currentEtag !== seenEtag) {
    setSeenEtag(currentEtag);
    if (currentEtag !== null && (formKey === null || !photoEtags.includes(currentEtag))) setFormKey(currentEtag);
  }
  // The notice lives here, above the form, because the form remounts whenever the etag changes (after a save,
  // delete or restore). Only the arrival from the create form is read from the router; every later action sets
  // the notice itself, so stale navigation state can never overwrite the message of the latest action.
  const [notice, setNotice] = useState<Notice | null>(() =>
    (location.state as LocationState | null)?.created ? { tone: 'success', text: t('admin.form.created') } : null,
  );

  if (recipeQuery.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} className={styles.page} data-cy="admin-form-loading">
        <Skeleton shape="heading" width="md" />
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  }
  if (recipeQuery.isError) {
    return (
      <QueryErrorView
        error={recipeQuery.error}
        onRetry={() => {
          void recipeQuery.refetch();
        }}
      />
    );
  }
  return (
    <RecipeForm
      // A new etag means the server content changed: start the form again from it.
      key={formKey ?? recipeQuery.data.etag}
      recipe={recipeQuery.data}
      notice={notice}
      onNotice={setNotice}
      onPhotoSaved={(saved) => {
        setPhotoEtags((list) => [...list, saved.etag]);
      }}
    />
  );
}

interface RecipeFormProps {
  recipe: AdminRecipeResponse | null;
  notice: Notice | null;
  onNotice: (notice: Notice | null) => void;
  /** Edit page only: a photo upload or removal produced this recipe version. */
  onPhotoSaved?: (saved: AdminRecipeResponse) => void;
}

function RecipeForm({ recipe, notice, onNotice: setNotice, onPhotoSaved }: RecipeFormProps) {
  const { t, i18n } = useTranslation();
  const lang = useLanguage();
  const capabilities = useCapabilities();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const [searchParams] = useSearchParams();
  const [form, setForm] = useState<RecipeFormState>(() => (recipe ? recipeToForm(recipe, lang) : emptyRecipeForm()));
  const { dirty, markClean } = useIsDirty(form);
  const guard = useUnsavedChangesGuard(dirty);
  // After the first failed Save the form is checked again on every change, so the errors follow what the user fixes.
  const [attempted, setAttempted] = useState(false);
  const [serverItems, setServerItems] = useState<SummaryItem[]>([]);
  const summaryRef = useRef<HTMLDivElement>(null);
  const [summaryFocus, setSummaryFocus] = useState(0);
  const built = attempted ? formToRequest(form) : null;
  const problems: FormError[] = built !== null && 'errors' in built ? built.errors : [];
  const [confirmDelete, setConfirmDelete] = useState(false);
  const deleteCancelRef = useRef<HTMLButtonElement>(null);

  // A failed submit moves focus to the error summary (its items link to the fields).
  useEffect(() => {
    if (summaryFocus > 0) summaryRef.current?.focus();
  }, [summaryFocus]);

  const etagHeader = { request: { headers: { 'If-Match': recipe?.etag ?? '' } } };
  const create = useCreateAdminRecipe();
  const update = useUpdateAdminRecipe(etagHeader);
  const remove = useDeleteAdminRecipe(etagHeader);
  const restore = useRestoreAdminRecipe(etagHeader);

  const isDeleted = recipe?.deletedAt != null;
  // A user recipe waiting for (or refused) approval: it is published only by approving it in the review queue, so the
  // visibility is not editable here (the request sends null = keep).
  const awaitingApproval =
    recipe?.origin === Origin.user && (recipe.visibility === Visibility.pending || recipe.visibility === Visibility.rejected);
  const fromSubmission = awaitingApproval && searchParams.get('from') === 'submission';
  const busy = create.isPending || update.isPending || remove.isPending || restore.isPending;

  const refreshLists = () => {
    void queryClient.invalidateQueries({
      predicate: (query) => typeof query.queryKey[0] === 'string' && query.queryKey[0].startsWith('/api/v1/admin/'),
    });
  };

  /** Failure handling shared by every write: 412 refetches, 409 branches on the problem code. */
  const onFailure = (failure: unknown) => {
    if (recipe && isApiError(failure) && failure.status === 412) {
      void queryClient.invalidateQueries({ queryKey: getGetAdminRecipeQueryKey(recipe.id) });
      setNotice({ tone: 'error', text: t('admin.form.staleRedo') });
      return;
    }
    if (recipe && isApiError(failure) && failure.status === 409) {
      void queryClient.invalidateQueries({ queryKey: getGetAdminRecipeQueryKey(recipe.id) });
    }
    setNotice({ tone: 'error', text: describeAdminError(t, failure) });
    // The server's field errors go to the summary and under their fields.
    const items = isApiError(failure)
      ? adminServerSummary(failure.problem.errors, FORM_LANGUAGES.filter((code) => form.translations[code].present))
      : [];
    setServerItems(items);
    if (items.length > 0) setSummaryFocus((n) => n + 1);
  };

  const onSaved = (saved: AdminRecipeResponse, text: string) => {
    queryClient.setQueryData(getGetAdminRecipeQueryKey(saved.id), saved);
    refreshLists();
    setNotice({ tone: 'success', text });
  };

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    if (isDeleted || busy) return;
    setNotice(null);
    setServerItems([]);
    setAttempted(true);
    const result = formToRequest(form);
    if ('errors' in result) {
      setSummaryFocus((n) => n + 1);
      return;
    }
    if (recipe) {
      update.mutate(
        { id: recipe.id, data: result.request },
        {
          onSuccess: (saved) => {
            markClean();
            onSaved(saved, t('admin.form.saved'));
          },
          onError: onFailure,
        },
      );
    } else {
      create.mutate(
        { data: result.request },
        {
          onSuccess: (created) => {
            queryClient.setQueryData(getGetAdminRecipeQueryKey(created.id), created);
            refreshLists();
            guard.allowNavigation();
            void navigate(paths.adminRecipeEdit(lang, created.id), { replace: true, state: { created: true } });
          },
          onError: onFailure,
        },
      );
    }
  };

  const runDelete = () => {
    if (!recipe) return;
    remove.mutate(
      { id: recipe.id },
      {
        onSuccess: () => {
          setConfirmDelete(false);
          refreshLists();
          setNotice({ tone: 'success', text: t('admin.form.deleted') });
        },
        onError: (failure) => {
          setConfirmDelete(false);
          onFailure(failure);
        },
      },
    );
  };

  const runRestore = () => {
    if (!recipe) return;
    setNotice(null);
    restore.mutate(
      { id: recipe.id },
      {
        onSuccess: (restored) => {
          onSaved(restored, t('admin.form.restored'));
        },
        onError: onFailure,
      },
    );
  };

  const patch = (changes: Partial<RecipeFormState>) => {
    setForm((previous) => ({ ...previous, ...changes }));
  };
  const patchTranslation = (code: FormLanguage, changes: Partial<TranslationForm>) => {
    setForm((previous) => ({
      ...previous,
      translations: { ...previous.translations, [code]: { ...previous.translations[code], ...changes } },
    }));
  };
  const patchIngredient = (index: number, changes: Partial<IngredientForm>) => {
    setForm((previous) => ({
      ...previous,
      ingredients: previous.ingredients.map((line, position) => (position === index ? { ...line, ...changes } : line)),
    }));
  };
  const patchStep = (index: number, code: FormLanguage, text: string) => {
    setForm((previous) => ({
      ...previous,
      steps: previous.steps.map((step, position) =>
        position === index ? { ...step, texts: { ...step.texts, [code]: text } } : step,
      ),
    }));
  };

  const present = FORM_LANGUAGES.filter((code) => form.translations[code].present);
  const cuisineCodes = [...new Set([...CUISINE_CODES, ...(form.cuisine ? [form.cuisine] : [])])];
  const title = recipe
    ? (recipe.translations.find((entry) => entry.lang === form.sourceLang)?.title ?? recipe.slug)
    : t('admin.form.newTitle');

  const describeProblem = (problem: FormError): string =>
    t(`admin.form.problem.${problem.key}`, {
      lang: problem.lang ? problem.lang.toUpperCase() : '',
      line: problem.line ?? 0,
      max: MAX_ITEMS,
    });

  const summaryItems: SummaryItem[] = [
    ...problems.map((problem) => ({
      key: `${problem.key}-${problem.lang ?? ''}-${problem.line ?? 0}`,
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

  const banner: ReactNode = notice ? (
    <p
      className={
        notice.tone === 'error' ? styles.bannerError : notice.tone === 'success' ? styles.bannerSuccess : styles.bannerInfo
      }
      role={notice.tone === 'error' ? 'alert' : 'status'}
      data-cy="admin-form-message"
    >
      {notice.text}
    </p>
  ) : null;

  return (
    <div className={styles.page} data-cy="admin-form">
      {guard.dialog}
      {recipe && fromSubmission ? (
        <Link to={paths.adminSubmission(lang, recipe.id)} className={styles.back} data-cy="admin-form-back-submission">
          <ChevronLeftIcon />
          {t('admin.form.backSubmission')}
        </Link>
      ) : (
        <Link to={paths.adminRecipes(lang)} className={styles.back} data-cy="admin-form-back">
          <ChevronLeftIcon />
          {t('admin.form.back')}
        </Link>
      )}
      <div className={recipeStyles.titleRow}>
        <h1 className={styles.title} data-cy="admin-form-title">
          {title}
        </h1>
        {recipe ? (
          <div className={recipeStyles.tags}>
            <Tag tone="neutral" data-cy="admin-form-origin">
              {t(`admin.recipes.originValue.${recipe.origin}`)}
            </Tag>
            <Tag tone="neutral" data-cy="admin-form-visibility">
              {t(`admin.recipes.visibilityValue.${recipe.visibility}`)}
            </Tag>
            {isDeleted ? (
              <Tag tone="missing" data-cy="admin-form-deleted">
                {t('admin.recipes.deletedBadge')}
              </Tag>
            ) : null}
          </div>
        ) : null}
      </div>

      {recipe ? (
        <p className={styles.lead}>
          <Link to={paths.recipe(lang, recipe.slug)} className={styles.inlineLink} data-cy="admin-form-public">
            {t('admin.recipe.viewPublic')}
          </Link>
          {isDeleted ? null : (
            <>
              {' · '}
              <Link to={paths.adminRecipe(lang, recipe.id)} className={styles.inlineLink} data-cy="admin-form-translations">
                {t('admin.form.openTranslations')}
              </Link>
            </>
          )}
        </p>
      ) : null}

      {isDeleted ? (
        <div className={styles.bannerInfo} data-cy="admin-form-deleted-banner">
          <p>{t('admin.form.deletedBanner')}</p>
          <div>
            <Button variant="primary" size="md" loading={restore.isPending} onClick={runRestore} data-cy="admin-form-restore">
              {t('admin.form.restore')}
            </Button>
          </div>
        </div>
      ) : null}

      {banner}
      {recipe && awaitingApproval && notice?.tone === 'success' ? (
        <p className={styles.lead}>
          <Link to={paths.adminSubmission(lang, recipe.id)} className={styles.inlineLink} data-cy="admin-form-saved-submission">
            {t('admin.form.backSubmission')}
          </Link>
        </p>
      ) : null}

      <form onSubmit={submit} noValidate data-cy="admin-form-form">
      <ErrorSummary
        ref={summaryRef}
        title={t('admin.form.problemsTitle')}
        items={summaryItems}
        onSelect={focusField}
        data-cy="admin-form-problems"
      />
      <p className={styles.hint}>{t('common.requiredNote')}</p>
      <fieldset className={recipeStyles.formBody} disabled={isDeleted || busy}>
        <section className={recipeStyles.section} aria-label={t('admin.form.details')} data-cy="admin-form-details">
          <h2 className={recipeStyles.sectionTitle}>{t('admin.form.details')}</h2>
          <div className={recipeStyles.grid}>
            <Input
              label={t('admin.form.servings')}
              inputMode="numeric"
              value={form.baseServings}
              onChange={(event) => {
                patch({ baseServings: event.target.value });
              }}
              required
              {...fieldProps(arf.servings)}
              data-cy="admin-form-servings"
            />
            <Input
              label={t('admin.form.minutes')}
              inputMode="numeric"
              value={form.minutes}
              onChange={(event) => {
                patch({ minutes: event.target.value });
              }}
              required
              {...fieldProps(arf.minutes)}
              data-cy="admin-form-minutes"
            />
            <Input
              label={t('admin.form.prepMinutes')}
              inputMode="numeric"
              value={form.prepMinutes}
              onChange={(event) => {
                patch({ prepMinutes: event.target.value });
              }}
              {...fieldProps(arf.prepMinutes)}
              data-cy="admin-form-prep-minutes"
            />
            <Input
              label={t('admin.form.cookMinutes')}
              inputMode="numeric"
              value={form.cookMinutes}
              onChange={(event) => {
                patch({ cookMinutes: event.target.value });
              }}
              {...fieldProps(arf.cookMinutes)}
              data-cy="admin-form-cook-minutes"
            />
            <Input
              label={t('admin.form.finalWeight')}
              hint={t('admin.form.finalWeightHint')}
              inputMode="numeric"
              value={form.finalWeightGrams}
              onChange={(event) => {
                patch({ finalWeightGrams: event.target.value });
              }}
              {...fieldProps(arf.finalWeight)}
              data-cy="admin-recipe-final-weight"
            />
            <Select
              label={t('admin.recipes.difficulty')}
              value={form.difficulty}
              options={[
                { value: '', label: t('admin.recipe.choose') },
                ...DIFFICULTIES.map((value) => ({ value, label: t(`difficulty.${value}`) })),
              ]}
              onChange={(event) => {
                patch({ difficulty: event.target.value });
              }}
              data-cy="admin-form-difficulty"
            />
            <Select
              label={t('admin.recipe.course')}
              value={form.course}
              options={[
                { value: '', label: t('admin.recipe.choose') },
                ...COURSES.map((value) => ({ value, label: t(`course.${value}`) })),
              ]}
              onChange={(event) => {
                patch({ course: event.target.value });
              }}
              data-cy="admin-form-course"
            />
            <Select
              label={t('admin.recipe.cuisine')}
              value={form.cuisine}
              options={[
                { value: '', label: t('admin.recipe.choose') },
                ...cuisineCodes.map((value) => ({ value, label: cuisineName(i18n, t, value) })),
              ]}
              onChange={(event) => {
                patch({ cuisine: event.target.value });
              }}
              data-cy="admin-form-cuisine"
            />
            {awaitingApproval ? null : (
              <Select
                label={t('admin.recipes.visibility')}
                value={form.visibility}
                options={[
                  ...(recipe ? [{ value: '', label: t('admin.form.keepVisibility') }] : []),
                  ...WRITABLE_VISIBILITY.map((value) => ({ value, label: t(`admin.recipes.visibilityValue.${value}`) })),
                ]}
                onChange={(event) => {
                  patch({ visibility: event.target.value });
                }}
                data-cy="admin-form-visibility-select"
              />
            )}
          </div>
          {awaitingApproval ? (
            <p className={styles.bannerInfo} role="status" data-cy="admin-form-visibility-locked">
              {t('admin.form.visibilityLocked')}
            </p>
          ) : null}
          <Input
            label={t('admin.form.sourceUrl')}
            hint={t('admin.form.sourceUrlHint')}
            type="url"
            value={form.sourceUrl}
            onChange={(event) => {
              patch({ sourceUrl: event.target.value });
            }}
            autoComplete="off"
            {...fieldProps(arf.sourceUrl)}
            data-cy="admin-form-source-url"
          />
        </section>

        <section className={recipeStyles.section} aria-label={t('admin.form.texts')} data-cy="admin-form-texts">
          <h2 className={recipeStyles.sectionTitle}>{t('admin.form.texts')}</h2>
          <div className={recipeStyles.langColumns}>
            {FORM_LANGUAGES.map((code) => {
              const translation = form.translations[code];
              if (!translation.present) {
                return (
                  <div key={code} className={recipeStyles.langBlock} data-cy={`admin-form-${code}`}>
                    <h3 className={styles.legend}>{t(`language.${code}`)}</h3>
                    <Button
                      variant="outline"
                      size="md"
                      iconStart={<PlusIcon />}
                      onClick={() => {
                        patchTranslation(code, { present: true });
                      }}
                      data-cy={`admin-form-${code}-add`}
                    >
                      {t('admin.form.addLanguage', { lang: code.toUpperCase() })}
                    </Button>
                  </div>
                );
              }
              const staysReviewed = translation.existing && translation.status === 'reviewed';
              return (
                <div key={code} className={recipeStyles.langBlock} data-cy={`admin-form-${code}`}>
                  <div className={recipeStyles.langHeader}>
                    <h3 className={styles.legend}>{t(`language.${code}`)}</h3>
                    {translation.status ? (
                      <Tag
                        tone={translation.status === 'reviewed' ? 'success' : translation.status === 'source' ? 'neutral' : 'missing'}
                        data-cy={`admin-form-${code}-status`}
                      >
                        {t(`admin.status.${translation.status}`)}
                      </Tag>
                    ) : null}
                  </div>
                  <Input
                    label={t('admin.recipe.fieldTitle')}
                    value={translation.title}
                    onChange={(event) => {
                      patchTranslation(code, { title: event.target.value });
                    }}
                    maxLength={LIMITS.title}
                    required
                    {...fieldProps(arf.title(code))}
                    data-cy={`admin-form-${code}-title`}
                  />
                  <Textarea
                    label={t('admin.recipe.fieldDescription')}
                    value={translation.description}
                    onChange={(event) => {
                      patchTranslation(code, { description: event.target.value });
                    }}
                    maxLength={LIMITS.description}
                    {...fieldProps(arf.description(code))}
                    data-cy={`admin-form-${code}-description`}
                  />
                  {code !== form.sourceLang ? (
                    <label className={recipeStyles.checkboxRow}>
                      <input
                        type="checkbox"
                        checked={translation.approve}
                        onChange={(event) => {
                          patchTranslation(code, { approve: event.target.checked });
                        }}
                        data-cy={`admin-form-${code}-approve`}
                      />
                      <span>{t('admin.form.approveOnSave')}</span>
                    </label>
                  ) : null}
                  {staysReviewed ? (
                    <p className={styles.hint} data-cy={`admin-form-${code}-reviewed-hint`}>
                      {t('admin.form.staysReviewed')}
                    </p>
                  ) : null}
                </div>
              );
            })}
          </div>
        </section>

        <section className={recipeStyles.section} aria-label={t('admin.recipe.ingredients')} data-cy="admin-form-ingredients">
          <h2 className={recipeStyles.sectionTitle}>{t('admin.recipe.ingredients')}</h2>
          {fieldErrors[arf.ingredients] ? (
            <p id={arf.ingredients} tabIndex={-1} className={recipeStyles.fieldError} data-cy="admin-form-ingredients-error">
              {fieldErrors[arf.ingredients]}
            </p>
          ) : null}
          <ol className={recipeStyles.items}>
            {form.ingredients.map((line, index) => (
              <IngredientRow
                key={line.key}
                line={line}
                index={index}
                total={form.ingredients.length}
                languages={present}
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
              disabled={form.ingredients.length >= MAX_ITEMS}
              onClick={() => {
                setForm((previous) => ({ ...previous, ingredients: [...previous.ingredients, emptyIngredient()] }));
              }}
              data-cy="admin-form-ingredient-add"
            >
              {t('admin.form.addIngredient')}
            </Button>
          </div>
        </section>

        <section className={recipeStyles.section} aria-label={t('admin.recipe.steps')} data-cy="admin-form-steps">
          <h2 className={recipeStyles.sectionTitle}>{t('admin.recipe.steps')}</h2>
          {fieldErrors[arf.steps] ? (
            <p id={arf.steps} tabIndex={-1} className={recipeStyles.fieldError} data-cy="admin-form-steps-error">
              {fieldErrors[arf.steps]}
            </p>
          ) : null}
          <ol className={recipeStyles.items}>
            {form.steps.map((step, index) => (
              <StepRow
                key={step.key}
                step={step}
                index={index}
                total={form.steps.length}
                languages={present}
                errors={fieldErrors}
                onText={(code, text) => {
                  patchStep(index, code, text);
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
              disabled={form.steps.length >= MAX_ITEMS}
              onClick={() => {
                setForm((previous) => ({ ...previous, steps: [...previous.steps, emptyStep()] }));
              }}
              data-cy="admin-form-step-add"
            >
              {t('admin.form.addStep')}
            </Button>
          </div>
        </section>
      </fieldset>

      <div className={recipeStyles.actions}>
        <Button
          variant="primary"
          size="lg"
          type="submit"
          disabled={isDeleted || busy}
          loading={create.isPending || update.isPending}
          data-cy="admin-form-save"
        >
          {recipe ? t('admin.form.save') : t('admin.form.create')}
        </Button>
        {recipe && !isDeleted ? (
          <Button
            variant="outline"
            size="lg"
            disabled={busy}
            iconStart={<TrashIcon />}
            onClick={() => {
              setConfirmDelete(true);
            }}
            data-cy="admin-form-delete"
          >
            {t('admin.form.delete')}
          </Button>
        ) : null}
        {recipe && awaitingApproval && !fromSubmission ? (
          <ButtonLink to={paths.adminSubmission(lang, recipe.id)} variant="outline" size="lg" data-cy="admin-form-to-submission">
            {t('admin.form.backSubmission')}
          </ButtonLink>
        ) : null}
        <ButtonLink
          to={recipe && fromSubmission ? paths.adminSubmission(lang, recipe.id) : paths.adminRecipes(lang)}
          variant="ghost"
          size="lg"
          data-cy="admin-form-cancel"
        >
          {t('admin.bulk.cancel')}
        </ButtonLink>
      </div>
      </form>

      {recipe && !isDeleted && capabilities.canReviewNutrition ? <RecipeNutritionSection recipeId={recipe.id} /> : null}

      {recipe ? (
        <RecipePhotoSection recipe={recipe} onSaved={onPhotoSaved} />
      ) : (
        <p className={styles.hint} data-cy="admin-photo-save-first">
          {t('admin.photo.saveFirst')}
        </p>
      )}

      <Modal
        open={confirmDelete}
        onClose={() => {
          setConfirmDelete(false);
        }}
        title={t('admin.form.deleteTitle')}
        description={t('admin.form.deleteBody')}
        initialFocusRef={deleteCancelRef}
        data-cy="admin-form-delete-dialog"
      >
        <div className={styles.dialogActions}>
          <Button variant="danger" size="lg" loading={remove.isPending} onClick={runDelete} data-cy="admin-form-delete-confirm">
            {t('admin.form.deleteConfirm')}
          </Button>
          <Button
            ref={deleteCancelRef}
            variant="ghost"
            size="lg"
            onClick={() => {
              setConfirmDelete(false);
            }}
            data-cy="admin-form-delete-cancel"
          >
            {t('admin.bulk.cancel')}
          </Button>
        </div>
      </Modal>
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
    <div className={recipeStyles.lineActions}>
      <Button
        variant="outline"
        size="sm"
        aria-disabled={index === 0}
        aria-label={t('admin.form.moveUp', { label })}
        onClick={() => {
          onMove(-1);
        }}
        data-cy={`${prefix}-${position}-up`}
      >
        {t('admin.form.up')}
      </Button>
      <Button
        variant="outline"
        size="sm"
        aria-disabled={index === total - 1}
        aria-label={t('admin.form.moveDown', { label })}
        onClick={() => {
          onMove(1);
        }}
        data-cy={`${prefix}-${position}-down`}
      >
        {t('admin.form.down')}
      </Button>
      <Button
        variant="ghost"
        size="sm"
        iconStart={<TrashIcon />}
        aria-disabled={total <= 1}
        aria-label={t('admin.form.remove', { label })}
        onClick={onRemove}
        data-cy={`${prefix}-${position}-remove`}
      >
        {t('admin.form.removeShort')}
      </Button>
    </div>
  );
}

interface IngredientRowProps {
  line: IngredientForm;
  index: number;
  total: number;
  languages: readonly FormLanguage[];
  /** Error texts by field id. */
  errors: Readonly<Record<string, string>>;
  onChange: (changes: Partial<IngredientForm>) => void;
  onMove: (delta: number) => void;
  onRemove: () => void;
}

function IngredientRow({ line, index, total, languages, errors, onChange, onMove, onRemove }: IngredientRowProps) {
  const { t } = useTranslation();
  const position = index + 1;
  const amountless = AMOUNTLESS_UNITS.has(line.unit);
  const fieldProps = (id: string) => (errors[id] === undefined ? { id } : { id, error: errors[id] });
  return (
    <li className={recipeStyles.item} data-cy="admin-form-ingredient">
      <div className={recipeStyles.itemHead}>
        <span className={recipeStyles.itemNumber}>{position}</span>
        <ReorderControls
          prefix="admin-form-ingredient"
          index={index}
          total={total}
          label={t('admin.form.ingredientLabel', { position })}
          onMove={onMove}
          onRemove={onRemove}
        />
      </div>
      <ProductPicker
        dataCyPrefix={`admin-form-ingredient-${position}`}
        position={position}
        productName={line.productName}
        {...fieldProps(arf.product(position))}
        onPick={(product) => {
          onChange({ productId: product.id, productName: product.name });
        }}
      />
      <div className={recipeStyles.grid}>
        <Select
          label={t('admin.form.unit')}
          value={line.unit}
          options={UNITS.map((value) => ({ value, label: t(`unit.${value}`) }))}
          onChange={(event) => {
            const unit = UNITS.find((value) => value === event.target.value);
            if (unit) onChange({ unit });
          }}
          data-cy={`admin-form-ingredient-${position}-unit`}
        />
        {amountless ? null : (
          <>
            <Input
              label={t('admin.form.amount')}
              inputMode="decimal"
              value={line.amount}
              onChange={(event) => {
                onChange({ amount: event.target.value });
              }}
              required
              {...fieldProps(arf.amount(position))}
              data-cy={`admin-form-ingredient-${position}-amount`}
            />
            <Input
              label={t('admin.form.amountMax')}
              inputMode="decimal"
              value={line.amountMax}
              onChange={(event) => {
                onChange({ amountMax: event.target.value });
              }}
              {...fieldProps(arf.amountMax(position))}
              data-cy={`admin-form-ingredient-${position}-amount-max`}
            />
          </>
        )}
      </div>
      <label className={recipeStyles.checkboxRow}>
        <input
          type="checkbox"
          checked={line.isOptional}
          onChange={(event) => {
            onChange({ isOptional: event.target.checked });
          }}
          data-cy={`admin-form-ingredient-${position}-optional`}
        />
        <span>{t('admin.form.optional')}</span>
      </label>
      <div className={recipeStyles.langColumns}>
        {languages.map((code) => (
          <Input
            key={code}
            label={t('admin.form.noteLang', { lang: code.toUpperCase() })}
            value={line.notes[code]}
            onChange={(event) => {
              onChange({ notes: { ...line.notes, [code]: event.target.value } });
            }}
            maxLength={LIMITS.note}
            {...fieldProps(arf.note(position, code))}
            data-cy={`admin-form-ingredient-${position}-note-${code}`}
          />
        ))}
      </div>
    </li>
  );
}

interface StepRowProps {
  step: StepForm;
  index: number;
  total: number;
  languages: readonly FormLanguage[];
  errors: Readonly<Record<string, string>>;
  onText: (lang: FormLanguage, text: string) => void;
  onMove: (delta: number) => void;
  onRemove: () => void;
}

function StepRow({ step, index, total, languages, errors, onText, onMove, onRemove }: StepRowProps) {
  const { t } = useTranslation();
  const position = index + 1;
  return (
    <li className={recipeStyles.item} data-cy="admin-form-step">
      <div className={recipeStyles.itemHead}>
        <span className={recipeStyles.itemNumber}>{position}</span>
        <ReorderControls
          prefix="admin-form-step"
          index={index}
          total={total}
          label={t('admin.form.stepLabel', { position })}
          onMove={onMove}
          onRemove={onRemove}
        />
      </div>
      <div className={recipeStyles.langColumns}>
        {languages.map((code) => (
          <Textarea
            key={code}
            label={t('admin.form.stepLang', { position, lang: code.toUpperCase() })}
            value={step.texts[code]}
            onChange={(event) => {
              onText(code, event.target.value);
            }}
            maxLength={LIMITS.step}
            rows={4}
            required
            {...(errors[arf.step(position, code)] === undefined ? { id: arf.step(position, code) } : { id: arf.step(position, code), error: errors[arf.step(position, code)] })}
            data-cy={`admin-form-step-${position}-${code}`}
          />
        ))}
      </div>
    </li>
  );
}
