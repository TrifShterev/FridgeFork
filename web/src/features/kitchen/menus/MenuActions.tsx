import { useRef, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import {
  useDeleteMyMenu,
  useRemoveSavedMenu,
  useRenameSavedMenu,
  useSaveMenu,
  useUpdateMyMenu,
} from '../../../api/generated/endpoints/me/me';
import type { KitchenMenuDto } from '../../../api/generated/model/kitchenMenuDto';
import { KitchenMenuKind } from '../../../api/generated/model/kitchenMenuKind';
import { KitchenTargetKind } from '../../../api/generated/model/kitchenTargetKind';
import { MealSlot } from '../../../api/generated/model/mealSlot';
import { todayIso } from '../../../lib/dates';
import { Button } from '../../../ui/Button/Button';
import { Input } from '../../../ui/Input/Input';
import { Modal } from '../../../ui/Modal/Modal';
import { useToast } from '../../../ui/Toast/toastContext';
import { useCapabilities } from '../../auth/session';
import { AddToCookbookModal } from '../cookbooks/AddToCookbookModal';
import { useInvalidateKitchen } from '../kitchenData';
import styles from '../Kitchen.module.css';
import { useMenuTitle } from '../kitchenText';
import { AddEntryModal } from '../planner/AddEntryModal';
import { useKitchenFailure } from '../useKitchenFailure';
import { MenuEditorModal } from './MenuEditorModal';

type Dialog = 'rename' | 'edit' | 'cookbook' | 'plan' | 'delete';
const MAX_NAME_LENGTH = 80;

function RenameMenuModal({ menu, onClose }: { menu: KitchenMenuDto; onClose: () => void }) {
  const { t } = useTranslation();
  const toast = useToast();
  const invalidate = useInvalidateKitchen();
  const failed = useKitchenFailure();
  const renameSaved = useRenameSavedMenu();
  const updateCustom = useUpdateMyMenu();
  const custom = menu.kind === KitchenMenuKind.custom;
  const [name, setName] = useState(menu.name ?? '');
  const [submitted, setSubmitted] = useState(false);
  // A custom menu always has a name; a saved menu may go back to its theme title.
  const error = custom && submitted && name.trim() === '' ? t('kitchen.menuEditor.nameRequired') : undefined;

  const done = () => {
    toast.show({ message: t('kitchen.menus.renamed'), tone: 'success', 'data-cy': 'kitchen-menu-renamed-toast' });
    invalidate('menus');
    onClose();
  };

  const onSubmit = (event: SyntheticEvent) => {
    event.preventDefault();
    setSubmitted(true);
    const trimmed = name.trim();
    if (custom) {
      if (trimmed === '') return;
      updateCustom.mutate(
        { menuId: menu.id, data: { name: trimmed, items: menu.items.map(({ recipeId, course }) => ({ recipeId, course })) } },
        { onSuccess: done, onError: failed },
      );
    } else {
      renameSaved.mutate({ menuId: menu.id, data: { name: trimmed === '' ? null : trimmed } }, { onSuccess: done, onError: failed });
    }
  };

  return (
    <Modal
      open
      onClose={onClose}
      title={t('kitchen.menus.renameTitle')}
      description={custom ? undefined : t('kitchen.menus.renameSavedLead')}
      data-cy="kitchen-menu-rename"
    >
      <form className={styles.form} onSubmit={onSubmit} noValidate>
        <Input
          label={t('kitchen.menuEditor.name')}
          value={name}
          maxLength={MAX_NAME_LENGTH}
          onChange={(event) => {
            setName(event.target.value);
          }}
          {...(error ? { error } : {})}
          autoComplete="off"
          data-cy="kitchen-menu-rename-name"
        />
        <div className={styles.formActions}>
          <Button variant="ghost" size="lg" onClick={onClose} data-cy="kitchen-menu-rename-cancel">
            {t('common.cancel')}
          </Button>
          <Button type="submit" variant="primary" size="lg" loading={renameSaved.isPending || updateCustom.isPending} data-cy="kitchen-menu-rename-save">
            {t('kitchen.menus.renameSave')}
          </Button>
        </div>
      </form>
    </Modal>
  );
}

function DeleteMenuModal({ menu, title, onClose }: { menu: KitchenMenuDto; title: string; onClose: () => void }) {
  const { t } = useTranslation();
  const toast = useToast();
  const invalidate = useInvalidateKitchen();
  const failed = useKitchenFailure();
  const remove = useDeleteMyMenu();
  const cancelRef = useRef<HTMLButtonElement>(null);
  return (
    <Modal
      open
      onClose={onClose}
      title={t('kitchen.menus.deleteTitle')}
      description={t('kitchen.menus.deleteBody', { title })}
      initialFocusRef={cancelRef}
      data-cy="kitchen-menu-delete-confirm"
    >
      <div className={styles.formActions}>
        <Button ref={cancelRef} variant="ghost" size="lg" onClick={onClose} data-cy="kitchen-menu-delete-cancel">
          {t('common.cancel')}
        </Button>
        <Button
          variant="danger"
          size="lg"
          loading={remove.isPending}
          onClick={() => {
            remove.mutate(
              { menuId: menu.id },
              {
                onSuccess: () => {
                  toast.show({ message: t('kitchen.menus.deleted'), tone: 'success', 'data-cy': 'kitchen-menu-deleted-toast' });
                  invalidate('menus');
                  onClose();
                },
                onError: failed,
              },
            );
          }}
          data-cy="kitchen-menu-delete-confirm-yes"
        >
          {t('kitchen.menus.deleteConfirm')}
        </Button>
      </div>
    </Modal>
  );
}

export interface MenuActionsProps {
  menu: KitchenMenuDto;
}

/**
 * The buttons under a menu card and the dialogs they open: rename, edit (custom), add to a cookbook, plan it,
 * remove (saved) or delete (custom). Cookbook and planner buttons show only on plans that include them.
 */
export function MenuActions({ menu }: MenuActionsProps) {
  const { t } = useTranslation();
  const toast = useToast();
  const invalidate = useInvalidateKitchen();
  const failed = useKitchenFailure();
  const menuTitle = useMenuTitle();
  const { canBuildMenus, canUseCookbooks, canUsePlanner } = useCapabilities();
  const removeSaved = useRemoveSavedMenu();
  const saveAgain = useSaveMenu();
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const close = () => {
    setDialog(null);
  };
  const custom = menu.kind === KitchenMenuKind.custom;
  const title = menuTitle(menu);
  const targetKind = custom ? KitchenTargetKind.customMenu : KitchenTargetKind.savedMenu;
  const open = (next: Dialog) => () => {
    setDialog(next);
  };

  return (
    <div className={styles.actions}>
      <Button variant="outline" size="sm" onClick={open('rename')} aria-label={t('kitchen.menus.renameAria', { title })} data-cy="kitchen-menu-rename-open">
        {t('kitchen.menus.rename')}
      </Button>
      {custom && canBuildMenus ? (
        <Button variant="outline" size="sm" onClick={open('edit')} aria-label={t('kitchen.menus.editAria', { title })} data-cy="kitchen-menu-edit">
          {t('kitchen.menus.edit')}
        </Button>
      ) : null}
      {canUseCookbooks ? (
        <Button variant="outline" size="sm" onClick={open('cookbook')} aria-label={t('kitchen.menus.addToCookbookAria', { title })} data-cy="kitchen-menu-add-to-cookbook">
          {t('kitchen.menus.addToCookbook')}
        </Button>
      ) : null}
      {canUsePlanner ? (
        <Button variant="outline" size="sm" onClick={open('plan')} aria-label={t('kitchen.menus.planAria', { title })} data-cy="kitchen-menu-plan">
          {t('kitchen.menus.plan')}
        </Button>
      ) : null}
      {custom ? (
        <Button variant="outline" size="sm" onClick={open('delete')} aria-label={t('kitchen.menus.deleteAria', { title })} data-cy="kitchen-menu-delete">
          {t('kitchen.menus.delete')}
        </Button>
      ) : (
        <Button
          variant="outline"
          size="sm"
          loading={removeSaved.isPending}
          aria-label={t('dashboard.removeMenu', { title })}
          onClick={() => {
            removeSaved.mutate(
              { menuId: menu.id },
              {
                onSuccess: () => {
                  const [starter, main, dessert] = ['starter', 'main', 'dessert'].map(
                    (course) => menu.items.find((item) => item.course === course)?.recipeId,
                  );
                  toast.show({
                    message: t('saved.menuRemoved'),
                    tone: 'success',
                    'data-cy': 'dashboard-removed-toast',
                    ...(starter && main && dessert
                      ? {
                          action: {
                            label: t('common.undo'),
                            onClick: () => {
                              saveAgain.mutate(
                                { menuId: menu.id, data: { starterId: starter, mainId: main, dessertId: dessert, theme: menu.theme } },
                                {
                                  onSuccess: () => {
                                    invalidate('saved', 'menus');
                                  },
                                  onError: failed,
                                },
                              );
                            },
                          },
                        }
                      : {}),
                  });
                  invalidate('saved', 'menus');
                },
                onError: failed,
              },
            );
          }}
          data-cy="dashboard-menu-remove"
        >
          {t('dashboard.remove')}
        </Button>
      )}

      {dialog === 'rename' ? <RenameMenuModal menu={menu} onClose={close} /> : null}
      {dialog === 'edit' ? <MenuEditorModal menu={menu} onClose={close} /> : null}
      {dialog === 'cookbook' ? <AddToCookbookModal target={{ kind: targetKind, id: menu.id, title }} onClose={close} /> : null}
      {dialog === 'plan' ? (
        <AddEntryModal date={todayIso()} slot={MealSlot.dinner} target={{ kind: targetKind, id: menu.id, title }} onClose={close} />
      ) : null}
      {dialog === 'delete' ? <DeleteMenuModal menu={menu} title={title} onClose={close} /> : null}
    </div>
  );
}
