import { useQueryClient } from '@tanstack/react-query';
import { useCallback, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useUnsavedChangesGuard } from '../../ui/UnsavedChanges/useUnsavedChangesGuard';
import { Link, useParams } from 'react-router';
import {
  getGetAdminRecipeQueryKey,
  useApproveTranslations,
  useConfirmRecipeClassification,
  useGetAdminRecipe,
} from '../../api/generated/endpoints/admin/admin';
import type { AdminRecipeResponse } from '../../api/generated/model/adminRecipeResponse';
import { ApprovalScope } from '../../api/generated/model/approvalScope';
import { Course } from '../../api/generated/model/course';
import { Language } from '../../api/generated/model/language';
import { TranslationStatus } from '../../api/generated/model/translationStatus';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { cuisineName } from '../../lib/cuisine';
import { Button } from '../../ui/Button/Button';
import { ChevronLeftIcon } from '../../ui/Icon/icons';
import { Select } from '../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Tag } from '../../ui/Tag/Tag';
import styles from './Admin.module.css';
import { describeAdminError } from './adminErrors';
import { CUISINE_CODES } from './cuisines';
import { TranslationEditor, type EditableLanguage } from './TranslationEditor';

const COURSES = Object.values(Course);

/** Recipe review: the source language beside the other translations, with course and cuisine and per-language approval. */
export function RecipeReviewPage() {
  const { t } = useTranslation();
  const { id = '' } = useParams();
  const recipeQuery = useGetAdminRecipe(id, { query: { enabled: id !== '', staleTime: 0 } });

  if (recipeQuery.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} className={styles.page} data-cy="admin-recipe-loading">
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
    <RecipeReview
      recipe={recipeQuery.data}
      onReload={() => {
        void recipeQuery.refetch();
      }}
    />
  );
}

interface RecipeReviewProps {
  recipe: AdminRecipeResponse;
  onReload: () => void;
}

function RecipeReview({ recipe, onReload }: RecipeReviewProps) {
  const { t, i18n } = useTranslation();
  const lang = useLanguage();
  const queryClient = useQueryClient();
  const [dirty, setDirty] = useState<Record<EditableLanguage, boolean>>({ bg: false, en: false, fi: false });
  const [message, setMessage] = useState<{ tone: 'success' | 'error'; text: string } | null>(null);

  const sourceLang = recipe.sourceLang;
  const source = recipe.translations.find((entry) => entry.lang === sourceLang);
  // Every language except the source one is a translation with its own editor.
  const editable = [Language.bg, Language.en, Language.fi].filter((code) => code !== sourceLang);

  const onDirtyChange = useCallback((editable: EditableLanguage, value: boolean) => {
    setDirty((previous) => (previous[editable] === value ? previous : { ...previous, [editable]: value }));
  }, []);

  const onSaved = (saved: AdminRecipeResponse) => {
    queryClient.setQueryData(getGetAdminRecipeQueryKey(recipe.id), saved);
    void queryClient.invalidateQueries({
      predicate: (query) => query.queryKey[0] === '/api/v1/admin/review-queue' || query.queryKey[0] === '/api/v1/admin/go-live-status',
    });
    setMessage({ tone: 'success', text: t('admin.recipe.saved') });
  };

  const approveBoth = useApproveTranslations();
  const draftsToApprove = recipe.translations.filter(
    (entry) => entry.lang !== sourceLang && entry.status === TranslationStatus.draft,
  ).length;
  const anyDirty = dirty.bg || dirty.en || dirty.fi;
  const guard = useUnsavedChangesGuard(anyDirty);
  // One button approves every draft translation (all languages except the source one); hidden when none is a draft.
  const showApproveBoth = draftsToApprove > 0;

  const runApproveBoth = () => {
    setMessage(null);
    approveBoth.mutate(
      {
        data: {
          scope: ApprovalScope.selection,
          langs: editable,
          recipeIds: [recipe.id],
          filter: null,
          expectedCount: draftsToApprove,
        },
      },
      {
        onSuccess: () => {
          setMessage({ tone: 'success', text: t('admin.recipe.approvedBoth') });
          void queryClient.invalidateQueries({
            predicate: (query) => typeof query.queryKey[0] === 'string' && query.queryKey[0].startsWith('/api/v1/admin/'),
          });
        },
        onError: (failure) => {
          setMessage({ tone: 'error', text: describeAdminError(t, failure) });
        },
      },
    );
  };

  return (
    <div className={styles.page} data-cy="admin-recipe">
      {guard.dialog}
      <Link to={paths.adminReview(lang)} className={styles.back} data-cy="admin-recipe-back">
        <ChevronLeftIcon />
        {t('admin.recipe.back')}
      </Link>
      <h1 className={styles.title} data-cy="admin-recipe-title">
        {source?.title ?? recipe.slug}
      </h1>
      <p className={styles.lead}>
        <Link to={paths.recipe(lang, recipe.slug)} className={styles.inlineLink} data-cy="admin-recipe-public">
          {t('admin.recipe.viewPublic')}
        </Link>
        {recipe.sourceCategory ? ` · ${t('admin.recipe.sourceCategory', { category: recipe.sourceCategory })}` : ''}
      </p>

      <ClassificationForm recipe={recipe} onSaved={onSaved} cuisineLabel={(code) => cuisineName(i18n, t, code)} />

      {showApproveBoth ? (
      <div className={styles.bothBar}>
        <Button
          variant="primary"
          size="md"
          disabled={anyDirty || draftsToApprove === 0 || approveBoth.isPending}
          loading={approveBoth.isPending}
          onClick={runApproveBoth}
          data-cy="admin-recipe-approve-both"
        >
          {t('admin.recipe.approveBoth')}
        </Button>
        {anyDirty ? (
          <span className={styles.hint} data-cy="admin-recipe-unsaved">
            {t('admin.recipe.unsavedHint')}
          </span>
        ) : null}
      </div>
      ) : null}

      {message ? (
        <p
          className={message.tone === 'error' ? styles.bannerError : styles.bannerSuccess}
          role={message.tone === 'error' ? 'alert' : 'status'}
          data-cy="admin-recipe-message"
        >
          {message.text}
        </p>
      ) : null}

      <div className={styles.columns}>
        <section
          className={styles.source}
          aria-labelledby={`admin-recipe-${sourceLang}-heading`}
          data-cy={`admin-recipe-${sourceLang}`}
        >
          <header className={styles.editorHeader}>
            <h2 id={`admin-recipe-${sourceLang}-heading`} className={styles.editorTitle}>
              {t('admin.recipe.sourceHeading', { language: t(`language.${sourceLang}`) })}
            </h2>
            <Tag tone="neutral">{t('admin.status.source')}</Tag>
          </header>
          <p className={styles.sourceTitle} data-cy={`admin-recipe-${sourceLang}-title`}>
            {source?.title}
          </p>
          {source?.description ? <p data-cy={`admin-recipe-${sourceLang}-description`}>{source.description}</p> : null}
          <h3 className={styles.legend}>{t('admin.recipe.steps')}</h3>
          <ol className={styles.sourceSteps}>
            {recipe.steps.map((step) => (
              <li key={step.order}>{step.texts.find((entry) => entry.lang === sourceLang)?.text}</li>
            ))}
          </ol>
        </section>
        {editable.map((code) => {
          const translation = recipe.translations.find((entry) => entry.lang === code);
          return translation ? (
            <TranslationEditor
              key={translation.etag}
              recipe={recipe}
              translation={translation}
              lang={code}
              onSaved={onSaved}
              onDirtyChange={onDirtyChange}
              onReload={onReload}
            />
          ) : null;
        })}
      </div>
    </div>
  );
}

interface ClassificationFormProps {
  recipe: AdminRecipeResponse;
  onSaved: (recipe: AdminRecipeResponse) => void;
  cuisineLabel: (code: string) => string;
}

function ClassificationForm({ recipe, onSaved, cuisineLabel }: ClassificationFormProps) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [course, setCourse] = useState<string>(recipe.course ?? '');
  const [cuisine, setCuisine] = useState<string>(recipe.cuisine ?? '');
  const [error, setError] = useState<string | null>(null);
  const confirm = useConfirmRecipeClassification();

  const cuisineCodes = [...new Set([...CUISINE_CODES, ...(recipe.cuisine ? [recipe.cuisine] : [])])];
  const changed = course !== (recipe.course ?? '') || cuisine !== (recipe.cuisine ?? '');
  const complete = course !== '' && cuisine !== '';
  const needsConfirm = recipe.classification !== 'confirmed';

  const submit = () => {
    const chosen = COURSES.find((value) => value === course);
    if (!chosen || cuisine === '') return;
    setError(null);
    confirm.mutate(
      { id: recipe.id, data: { course: chosen, cuisine } },
      {
        onSuccess: () => {
          // PATCH returns no recipe, so reload it to show the confirmed classification.
          void queryClient.invalidateQueries({ queryKey: getGetAdminRecipeQueryKey(recipe.id) });
          onSaved({ ...recipe, course: chosen, cuisine, classification: 'confirmed' });
        },
        onError: (failure) => {
          setError(describeAdminError(t, failure));
        },
      },
    );
  };

  return (
    <section className={styles.classification} aria-label={t('admin.recipe.classification')} data-cy="admin-recipe-classification">
      <Select
        label={t('admin.recipe.course')}
        value={course}
        options={[
          { value: '', label: t('admin.recipe.choose') },
          ...COURSES.map((value) => ({ value, label: t(`course.${value}`) })),
        ]}
        onChange={(event) => {
          setCourse(event.target.value);
        }}
        data-cy="admin-recipe-course"
      />
      <Select
        label={t('admin.recipe.cuisine')}
        value={cuisine}
        options={[
          { value: '', label: t('admin.recipe.choose') },
          ...cuisineCodes.map((value) => ({ value, label: cuisineLabel(value) })),
        ]}
        onChange={(event) => {
          setCuisine(event.target.value);
        }}
        data-cy="admin-recipe-cuisine"
      />
      <div className={styles.classificationActions}>
        <Tag tone={recipe.classification === 'confirmed' ? 'success' : 'notice'} data-cy="admin-recipe-classification-status">
          {t(`admin.classification.${recipe.classification}`)}
        </Tag>
        <Button
          variant="outline"
          size="md"
          disabled={!complete || (!changed && !needsConfirm)}
          loading={confirm.isPending}
          onClick={submit}
          data-cy="admin-recipe-classification-save"
        >
          {t('admin.recipe.confirmClassification')}
        </Button>
      </div>
      {error ? (
        <p className={styles.bannerError} role="alert" data-cy="admin-recipe-classification-error">
          {error}
        </p>
      ) : null}
    </section>
  );
}
