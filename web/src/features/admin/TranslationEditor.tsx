import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useSaveRecipeTranslation } from '../../api/generated/endpoints/admin/admin';
import type { AdminRecipeResponse } from '../../api/generated/model/adminRecipeResponse';
import type { AdminTranslationDto } from '../../api/generated/model/adminTranslationDto';
import type { Language } from '../../api/generated/model/language';
import type { SaveTranslationRequest } from '../../api/generated/model/saveTranslationRequest';
import { TranslationStatus } from '../../api/generated/model/translationStatus';
import { Button } from '../../ui/Button/Button';
import { Input } from '../../ui/Input/Input';
import { Tag } from '../../ui/Tag/Tag';
import { Textarea } from '../../ui/Textarea/Textarea';
import styles from './Admin.module.css';
import { describeAdminError } from './adminErrors';

/** Any language except the recipe's source language (`sourceLang`) can be edited as a translation. */
export type EditableLanguage = Language;

interface Draft {
  title: string;
  description: string;
  steps: Record<number, string>;
  notes: Record<string, string>;
  names: Record<string, string>;
}

function textFor(texts: readonly { lang: Language; text: string }[], lang: Language): string {
  return texts.find((entry) => entry.lang === lang)?.text ?? '';
}

/** The values the server currently holds for one language, in editable form. */
function initialDraft(recipe: AdminRecipeResponse, translation: AdminTranslationDto, lang: Language): Draft {
  const steps: Record<number, string> = {};
  for (const step of recipe.steps) steps[step.order] = textFor(step.texts, lang);
  const notes: Record<string, string> = {};
  const names: Record<string, string> = {};
  for (const ingredient of recipe.ingredients) {
    notes[ingredient.ingredientId] = textFor(ingredient.notes, lang);
    names[ingredient.productId] = ingredient.productNames.find((entry) => entry.lang === lang)?.name ?? '';
  }
  return { title: translation.title, description: translation.description ?? '', steps, notes, names };
}

function changedKeys<K extends string | number>(current: Record<K, string>, original: Record<K, string>): K[] {
  return (Object.keys(current) as K[]).filter((key) => current[key] !== original[key]);
}

export interface TranslationEditorProps {
  recipe: AdminRecipeResponse;
  translation: AdminTranslationDto;
  lang: EditableLanguage;
  onSaved: (recipe: AdminRecipeResponse) => void;
  onDirtyChange: (lang: EditableLanguage, dirty: boolean) => void;
  /** Reload the recipe (after a stale-version 412) to start again from the server's text. */
  onReload: () => void;
}

/**
 * Edits one translation next to its source (the recipe's `sourceLang`, shown under each field). Saves with `If-Match` set
 * to the translation's etag; a stale version (412) asks for a reload instead of overwriting.
 */
export function TranslationEditor({ recipe, translation, lang, onSaved, onDirtyChange, onReload }: TranslationEditorProps) {
  const { t } = useTranslation();
  const original = initialDraft(recipe, translation, lang);
  const sourceLang = recipe.sourceLang;
  const sourceLabel = sourceLang.toUpperCase();
  const sourceTranslation = recipe.translations.find((entry) => entry.lang === sourceLang);
  const sourceDraft = sourceTranslation ? initialDraft(recipe, sourceTranslation, sourceLang) : null;
  const [draft, setDraft] = useState<Draft>(original);
  const [error, setError] = useState<{ message: string; stale: boolean } | null>(null);
  const [titleError, setTitleError] = useState(false);
  const save = useSaveRecipeTranslation({ request: { headers: { 'If-Match': translation.etag } } });

  const stepOrders = recipe.steps.map((step) => step.order);
  const changedSteps = changedKeys(draft.steps, original.steps);
  const changedNotes = changedKeys(draft.notes, original.notes);
  const changedNames = changedKeys(draft.names, original.names);
  const dirty =
    draft.title !== original.title ||
    draft.description !== original.description ||
    changedSteps.length > 0 ||
    changedNotes.length > 0 ||
    changedNames.length > 0;

  useEffect(() => {
    onDirtyChange(lang, dirty);
  }, [dirty, lang, onDirtyChange]);

  const submit = (approve: boolean) => {
    if (draft.title.trim() === '') {
      setTitleError(true);
      return;
    }
    setTitleError(false);
    setError(null);
    const data: SaveTranslationRequest = {
      title: draft.title.trim(),
      description: draft.description.trim() === '' ? null : draft.description.trim(),
      steps: changedSteps.length > 0 ? stepOrders.map((order) => ({ order, text: draft.steps[order] ?? '' })) : null,
      ingredientNotes:
        changedNotes.length > 0
          ? changedNotes.map((ingredientId) => ({ ingredientId, note: (draft.notes[ingredientId] ?? '').trim() || null }))
          : null,
      productNames:
        changedNames.length > 0
          ? changedNames.map((productId) => ({ productId, name: (draft.names[productId] ?? '').trim() }))
          : null,
      approve,
    };
    save.mutate(
      { id: recipe.id, lang, data },
      {
        onSuccess: onSaved,
        onError: (failure) => {
          setError({
            message: describeAdminError(t, failure),
            stale: failure.status === 412,
          });
        },
      },
    );
  };

  const reviewed = translation.status === TranslationStatus.reviewed;
  const firstIngredientByProduct = new Map<string, number>();
  for (const ingredient of recipe.ingredients) {
    if (!firstIngredientByProduct.has(ingredient.productId)) {
      firstIngredientByProduct.set(ingredient.productId, ingredient.position);
    }
  }

  return (
    <section className={styles.editor} aria-labelledby={`admin-recipe-${lang}-heading`} data-cy={`admin-recipe-${lang}`}>
      <header className={styles.editorHeader}>
        <h2 id={`admin-recipe-${lang}-heading`} className={styles.editorTitle}>
          {t(`language.${lang}`)}
        </h2>
        <Tag tone={reviewed ? 'success' : 'missing'} data-cy={`admin-recipe-${lang}-status`}>
          {t(`admin.status.${translation.status}`)}
        </Tag>
      </header>
      {reviewed && translation.reviewedBy ? (
        <p className={styles.hint} data-cy={`admin-recipe-${lang}-reviewed-by`}>
          {t('admin.recipe.reviewedBy', { name: translation.reviewedBy })}
        </p>
      ) : null}

      <Input
        label={t('admin.recipe.fieldTitle')}
        hint={sourceDraft?.title ? t('admin.recipe.source', { lang: sourceLabel, text: sourceDraft.title }) : undefined}
        value={draft.title}
        onChange={(event) => {
          setDraft({ ...draft, title: event.target.value });
        }}
        maxLength={200}
        error={titleError ? t('admin.recipe.titleRequired') : undefined}
        data-cy={`admin-recipe-${lang}-title`}
      />
      <Textarea
        label={t('admin.recipe.fieldDescription')}
        hint={sourceDraft?.description ? t('admin.recipe.source', { lang: sourceLabel, text: sourceDraft.description }) : undefined}
        value={draft.description}
        onChange={(event) => {
          setDraft({ ...draft, description: event.target.value });
        }}
        maxLength={2000}
        data-cy={`admin-recipe-${lang}-description`}
      />

      {recipe.ingredients.length > 0 ? (
        <fieldset className={styles.fieldset}>
          <legend className={styles.legend}>{t('admin.recipe.ingredients')}</legend>
          {recipe.ingredients.map((ingredient) => {
            const isFirst = firstIngredientByProduct.get(ingredient.productId) === ingredient.position;
            const sourceName = sourceDraft?.names[ingredient.productId];
            const sourceNote = sourceDraft?.notes[ingredient.ingredientId];
            return (
              <div key={ingredient.ingredientId} className={styles.ingredient}>
                {isFirst ? (
                  <Input
                    label={t('admin.recipe.productName', { position: ingredient.position })}
                    hint={sourceName ? t('admin.recipe.source', { lang: sourceLabel, text: sourceName }) : undefined}
                    value={draft.names[ingredient.productId] ?? ''}
                    onChange={(event) => {
                      setDraft({ ...draft, names: { ...draft.names, [ingredient.productId]: event.target.value } });
                    }}
                    maxLength={200}
                    data-cy={`admin-recipe-${lang}-product-${ingredient.position}`}
                  />
                ) : null}
                {sourceNote || draft.notes[ingredient.ingredientId] ? (
                  <Input
                    label={t('admin.recipe.ingredientNote', { position: ingredient.position })}
                    hint={sourceNote ? t('admin.recipe.source', { lang: sourceLabel, text: sourceNote }) : undefined}
                    value={draft.notes[ingredient.ingredientId] ?? ''}
                    onChange={(event) => {
                      setDraft({
                        ...draft,
                        notes: { ...draft.notes, [ingredient.ingredientId]: event.target.value },
                      });
                    }}
                    maxLength={500}
                    data-cy={`admin-recipe-${lang}-note-${ingredient.position}`}
                  />
                ) : null}
              </div>
            );
          })}
        </fieldset>
      ) : null}

      {recipe.steps.length > 0 ? (
        <fieldset className={styles.fieldset}>
          <legend className={styles.legend}>{t('admin.recipe.steps')}</legend>
          {recipe.steps.map((step) => {
            const sourceStep = sourceDraft?.steps[step.order];
            return (
              <Textarea
                key={step.order}
                label={t('admin.recipe.step', { order: step.order })}
                hint={sourceStep ? t('admin.recipe.source', { lang: sourceLabel, text: sourceStep }) : undefined}
                value={draft.steps[step.order] ?? ''}
                onChange={(event) => {
                  setDraft({ ...draft, steps: { ...draft.steps, [step.order]: event.target.value } });
                }}
                maxLength={4000}
                data-cy={`admin-recipe-${lang}-step-${step.order}`}
              />
            );
          })}
        </fieldset>
      ) : null}

      {error ? (
        <div className={styles.bannerError} role="alert" data-cy={`admin-recipe-${lang}-error`}>
          <p>{error.message}</p>
          {error.stale ? (
            <Button variant="outline" size="sm" onClick={onReload} data-cy={`admin-recipe-${lang}-reload`}>
              {t('admin.recipe.reload')}
            </Button>
          ) : null}
        </div>
      ) : null}

      <div className={styles.editorActions}>
        <Button
          variant="outline"
          size="md"
          disabled={!dirty || save.isPending}
          loading={save.isPending && !save.variables.data.approve}
          onClick={() => {
            submit(false);
          }}
          data-cy={`admin-recipe-${lang}-save`}
        >
          {t('admin.recipe.save')}
        </Button>
        <Button
          variant="primary"
          size="md"
          disabled={(reviewed && !dirty) || save.isPending}
          loading={save.isPending && save.variables.data.approve}
          onClick={() => {
            submit(true);
          }}
          data-cy={`admin-recipe-${lang}-approve`}
        >
          {dirty ? t('admin.recipe.saveApprove') : t('admin.recipe.approve')}
        </Button>
      </div>
    </section>
  );
}
