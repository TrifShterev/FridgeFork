import { useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useCreateMyMenu, useUpdateMyMenu } from '../../../api/generated/endpoints/me/me';
import { Course } from '../../../api/generated/model/course';
import type { KitchenMenuDto } from '../../../api/generated/model/kitchenMenuDto';
import { KitchenTargetKind } from '../../../api/generated/model/kitchenTargetKind';
import { Button } from '../../../ui/Button/Button';
import { ArrowDownIcon, ArrowUpIcon, TrashIcon } from '../../../ui/Icon/icons';
import { Input } from '../../../ui/Input/Input';
import { Modal } from '../../../ui/Modal/Modal';
import { ModalCancel } from '../../../ui/Modal/ModalCancel';
import { useIsDirty } from '../../../ui/UnsavedChanges/useIsDirty';
import { Select } from '../../../ui/Select/Select';
import { useToast } from '../../../ui/Toast/toastContext';
import { ItemPicker } from '../ItemPicker';
import { useInvalidateKitchen } from '../kitchenData';
import styles from '../Kitchen.module.css';
import { useKitchenFailure } from '../useKitchenFailure';
import { pickKey, usePickables, type PickItem } from '../usePickables';

/** The most dishes a menu holds (the API's cap). */
export const MAX_MENU_ITEMS = 12;
const MAX_NAME_LENGTH = 80;
const COURSES = Object.values(Course);

interface Row {
  recipeId: string;
  course: Course;
  /** null: the recipe is no longer available. */
  title: string | null;
}

function startingRows(menu: KitchenMenuDto | undefined): Row[] {
  return (menu?.items ?? []).map((item) => ({ recipeId: item.recipeId, course: item.course, title: item.recipe?.title ?? null }));
}

function defaultCourse(item: PickItem): Course {
  return COURSES.find((course) => course === item.course) ?? Course.main;
}

export interface MenuEditorModalProps {
  /** The custom menu to edit; none creates a new one. */
  menu?: KitchenMenuDto;
  onClose: () => void;
}

/** Builds or edits a custom menu: a name, then dishes picked from saved and own recipes, each with its course. */
export function MenuEditorModal({ menu, onClose }: MenuEditorModalProps) {
  const { t } = useTranslation();
  const toast = useToast();
  const invalidate = useInvalidateKitchen();
  const failed = useKitchenFailure();
  const create = useCreateMyMenu();
  const update = useUpdateMyMenu();
  const pickables = usePickables({ menus: false });
  const [name, setName] = useState(menu?.name ?? '');
  const [rows, setRows] = useState<Row[]>(() => startingRows(menu));
  const [submitted, setSubmitted] = useState(false);
  const { dirty } = useIsDirty({ name, rows: rows.map(({ recipeId, course }) => ({ recipeId, course })) });
  const saving = create.isPending || update.isPending;

  const nameError = submitted && name.trim() === '' ? t('kitchen.menuEditor.nameRequired') : undefined;
  const itemsError = submitted && rows.length === 0 ? t('kitchen.menuEditor.itemsRequired') : undefined;
  const selected = new Set(rows.map((row) => pickKey(KitchenTargetKind.recipe, row.recipeId)));
  const full = rows.length >= MAX_MENU_ITEMS;
  const disabled = full ? new Set(pickables.items.filter((item) => !selected.has(item.key)).map((item) => item.key)) : undefined;
  const gone = t('dashboard.menuDishGone');

  const move = (index: number, by: -1 | 1) => {
    setRows((current) => {
      const target = index + by;
      const a = current[index];
      const b = current[target];
      if (a === undefined || b === undefined) return current;
      const next = [...current];
      next[index] = b;
      next[target] = a;
      return next;
    });
  };

  const toggle = (item: PickItem) => {
    setRows((current) => {
      if (current.some((row) => row.recipeId === item.id)) return current.filter((row) => row.recipeId !== item.id);
      if (current.length >= MAX_MENU_ITEMS) return current;
      return [...current, { recipeId: item.id, course: defaultCourse(item), title: item.title }];
    });
  };

  const onSubmit = (event: SyntheticEvent) => {
    event.preventDefault();
    setSubmitted(true);
    if (name.trim() === '' || rows.length === 0) return;
    const data = { name: name.trim(), items: rows.map((row) => ({ recipeId: row.recipeId, course: row.course })) };
    const done = (message: string) => {
      toast.show({ message, tone: 'success', 'data-cy': 'kitchen-menu-saved-toast' });
      invalidate('menus');
      onClose();
    };
    if (menu) {
      update.mutate(
        { menuId: menu.id, data },
        {
          onSuccess: () => {
            done(t('kitchen.menus.updated'));
          },
          onError: failed,
        },
      );
    } else {
      create.mutate(
        { data },
        {
          onSuccess: () => {
            done(t('kitchen.menus.created'));
          },
          onError: failed,
        },
      );
    }
  };

  return (
    <Modal
      open
      onClose={onClose}
      title={menu ? t('kitchen.menuEditor.editTitle') : t('kitchen.menuEditor.createTitle')}
      description={t('kitchen.menuEditor.lead', { max: MAX_MENU_ITEMS })}
      className={styles.dialog}
      dirty={dirty}
      confirmCloseWhenDirty
      data-cy="kitchen-menu-editor"
    >
      <form className={styles.form} onSubmit={onSubmit} noValidate>
        <Input
          label={t('kitchen.menuEditor.name')}
          value={name}
          maxLength={MAX_NAME_LENGTH}
          onChange={(event) => {
            setName(event.target.value);
          }}
          {...(nameError ? { error: nameError } : {})}
          autoComplete="off"
          data-cy="kitchen-menu-editor-name"
        />

        <section className={styles.section} aria-labelledby="kitchen-menu-editor-dishes">
          <h3 id="kitchen-menu-editor-dishes" className={styles.h3}>
            {t('kitchen.menuEditor.dishes')}
          </h3>
          <p className={styles.muted} data-cy="kitchen-menu-editor-count">
            {t('kitchen.menuEditor.count', { count: rows.length, max: MAX_MENU_ITEMS })}
          </p>
          {rows.length === 0 ? (
            <p className={itemsError ? styles.error : styles.muted} data-cy="kitchen-menu-editor-empty">
              {itemsError ?? t('kitchen.menuEditor.noDishes')}
            </p>
          ) : (
            <ul className={styles.rows} data-cy="kitchen-menu-editor-items">
              {rows.map((row, index) => (
                <li key={row.recipeId} className={styles.row} data-cy="kitchen-menu-editor-item">
                  <div className={styles.rowMain}>
                    <span className={row.title === null ? styles.gone : styles.rowTitle}>{row.title ?? gone}</span>
                  </div>
                  <div className={styles.rowControls}>
                    <Select
                      label={t('kitchen.menuEditor.course')}
                      value={row.course}
                      options={COURSES.map((course) => ({ value: course, label: t(`course.${course}`) }))}
                      onChange={(event) => {
                        const course = COURSES.find((value) => value === event.target.value);
                        if (course === undefined) return;
                        setRows((current) => current.map((entry) => (entry.recipeId === row.recipeId ? { ...entry, course } : entry)));
                      }}
                      data-cy="kitchen-menu-editor-course"
                    />
                    <Button
                      variant="outline"
                      size="md"
                      disabled={index === 0}
                      aria-label={t('kitchen.menuEditor.moveUp', { title: row.title ?? gone })}
                      onClick={() => {
                        move(index, -1);
                      }}
                      data-cy="kitchen-menu-editor-up"
                    >
                      <ArrowUpIcon />
                    </Button>
                    <Button
                      variant="outline"
                      size="md"
                      disabled={index === rows.length - 1}
                      aria-label={t('kitchen.menuEditor.moveDown', { title: row.title ?? gone })}
                      onClick={() => {
                        move(index, 1);
                      }}
                      data-cy="kitchen-menu-editor-down"
                    >
                      <ArrowDownIcon />
                    </Button>
                    <Button
                      variant="outline"
                      size="md"
                      aria-label={t('kitchen.menuEditor.removeDish', { title: row.title ?? gone })}
                      onClick={() => {
                        setRows((current) => current.filter((entry) => entry.recipeId !== row.recipeId));
                      }}
                      data-cy="kitchen-menu-editor-remove"
                    >
                      <TrashIcon />
                    </Button>
                  </div>
                </li>
              ))}
            </ul>
          )}
        </section>

        <section className={styles.section} aria-labelledby="kitchen-menu-editor-pick">
          <h3 id="kitchen-menu-editor-pick" className={styles.h3}>
            {t('kitchen.menuEditor.pick')}
          </h3>
          <ItemPicker
            items={pickables.items}
            mode="multi"
            selected={selected}
            {...(disabled ? { disabled } : {})}
            onToggle={toggle}
            loading={pickables.isLoading}
            filterLabel={t('kitchen.picker.filterRecipes')}
            emptyText={t('kitchen.picker.noRecipes')}
            data-cy="kitchen-menu-editor-picker"
          />
          {full ? (
            <p className={styles.muted} data-cy="kitchen-menu-editor-full">
              {t('kitchen.menuEditor.full', { max: MAX_MENU_ITEMS })}
            </p>
          ) : null}
        </section>

        <div className={styles.formActions}>
          <ModalCancel onClose={onClose} data-cy="kitchen-menu-editor-cancel" />
          <Button type="submit" variant="primary" size="lg" loading={saving} data-cy="kitchen-menu-editor-save">
            {t('kitchen.menuEditor.save')}
          </Button>
        </div>
      </form>
    </Modal>
  );
}
