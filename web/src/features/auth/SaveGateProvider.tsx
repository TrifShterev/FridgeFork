import { useQueryClient } from '@tanstack/react-query';
import type { TFunction } from 'i18next';
import { useCallback, useMemo, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useLocation, useNavigate } from 'react-router';
import { trackRecipeSaved } from '../../analytics/events';
import { useIsSignedIn } from '../../api/authToken';
import {
  getGetDashboardQueryKey,
  useRemoveSavedMenu,
  useRemoveSavedRecipe,
  useSaveMenu,
  useSaveRecipe,
} from '../../api/generated/endpoints/me/me';
import type { AddShoppingListItemsResponse } from '../../api/generated/model/addShoppingListItemsResponse';
import type { CapabilitiesDto } from '../../api/generated/model/capabilitiesDto';
import type { CurrentUserDto } from '../../api/generated/model/currentUserDto';
import { isApiError } from '../../api/problem';
import { paths, type GateReason } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { compareParams, usePlanLimitsOrUndefined, type PlanLimits } from '../../lib/planLimits';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { BookIcon, BookmarkIcon, CalendarIcon, CartIcon, FridgeIcon, LockIcon, PrintIcon, SpinIcon } from '../../ui/Icon/icons';
import { Modal } from '../../ui/Modal/Modal';
import { useToast } from '../../ui/Toast/toastContext';
import { FridgeNameDialog } from '../fridge/FridgeNameDialog';
import { whenFridgeIdle } from '../fridge/useFridge';
import { addSummary } from '../shoppingList/shoppingListText';
import { usePantryReminder } from '../shoppingList/usePantryReminder';
import { useAddToShoppingList, useShoppingListFailure } from '../shoppingList/useShoppingList';
import styles from './SaveGate.module.css';
import { LIMIT_MESSAGE_KEY } from './limitMessages';
import {
  rememberPendingSave,
  SaveGateContext,
  takePendingSave,
  type LoginReason,
  type PendingSave,
  type SaveGateApi,
  type ShoppingListTarget,
  type UnsaveTarget,
  type UpsellFeature,
} from './saveGateContext';
import { UpsellCta } from '../pro/UpsellPrompt';
import { proPath, useNextPlan } from '../pro/useNextPlan';
import { useCapabilities } from './session';

/** `login` is only for a signed-in user whose session ended (a guest goes to the plans page instead). */
type Dialog = { type: 'login' } | { type: 'upsell'; feature: UpsellFeature } | { type: 'saveFridge' };

/**
 * Screen 4: the "Log in to save" modal (Create free account, Log in, Not now), plus the real saves for
 * signed-in users and the Pro upsell modal. Pages reach it through useSaveGate().
 */
export function SaveGateProvider({ children }: { children: ReactNode }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const navigate = useNavigate();
  const location = useLocation();
  const capabilities = useCapabilities();
  const toast = useToast();
  const queryClient = useQueryClient();
  const limits = usePlanLimitsOrUndefined();
  const nextPlan = useNextPlan();
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const { mutateAsync: saveRecipe } = useSaveRecipe();
  const { mutateAsync: removeRecipe } = useRemoveSavedRecipe();
  const { mutateAsync: saveMenu } = useSaveMenu();
  const { mutateAsync: removeMenu } = useRemoveSavedMenu();
  const { mutateAsync: addItems } = useAddToShoppingList();
  const listFailure = useShoppingListFailure();
  const remindPantry = usePantryReminder();

  const failed = useCallback(
    (error: unknown, pending: PendingSave | null) => {
      if (isApiError(error)) {
        if (error.status === 401) {
          // The session is gone (refresh failed): ask to log in again and keep the request.
          rememberPendingSave(pending);
          setDialog({ type: 'login' });
          return;
        }
        if (error.status === 409 && error.problem.code === 'saved-limit-reached') {
          // `kind` says what hit its cap; an older answer without it reads as the generic text.
          const { kind, limit } = error.problem;
          toast.show({
            message:
              kind === undefined || limit === undefined
                ? t('saved.limitReached')
                : t(LIMIT_MESSAGE_KEY[kind], { limit }),
            tone: 'info',
            durationMs: 9000,
            action: { label: t('saved.limitAction'), to: proPath(lang, nextPlan) },
            'data-cy': 'saved-limit-toast',
          });
          return;
        }
        if (error.status === 403 && pending?.kind === 'menu') {
          setDialog({ type: 'upsell', feature: 'saveMenu' });
          return;
        }
        if (error.status === 403 && pending?.kind === 'fridge') {
          setDialog({ type: 'upsell', feature: 'extraFridges' });
          return;
        }
        if (error.status === 404) {
          toast.show({
            message: t('saved.notListed'),
            tone: 'error',
            'data-cy': 'saved-error',
          });
          return;
        }
        if (error.kind === 'network') {
          toast.show({
            message: t('errors.network'),
            tone: 'error',
            'data-cy': 'saved-error',
          });
          return;
        }
      }
      toast.show({
        message: t('errors.generic'),
        tone: 'error',
        'data-cy': 'saved-error',
      });
    },
    [lang, nextPlan, t, toast],
  );

  const refreshDashboard = useCallback(() => {
    void queryClient.invalidateQueries({ queryKey: getGetDashboardQueryKey() });
  }, [queryClient]);

  /** Summary toast for an add that went through, with the way to the list (and the save message when it came with one). */
  const listAdded = useCallback(
    (result: AddShoppingListItemsResponse, options: { saved?: string }) => {
      const summary = addSummary(t, result);
      toast.show({
        message:
          options.saved === undefined
            ? summary
            : t('shoppingList.toastSavedAndAdded', {
                saved: options.saved,
                added: summary,
              }),
        tone: 'success',
        durationMs: 8000,
        action: {
          label: t('shoppingList.viewList'),
          to: paths.shoppingList(lang),
        },
        'data-cy': 'shopping-list-added-toast',
      });
      remindPantry(result.pantryStaplesAdded);
    },
    [lang, remindPantry, t, toast],
  );

  const listFailed = useCallback(
    (error: unknown, pending: PendingSave) => {
      if (isApiError(error) && error.status === 401) {
        rememberPendingSave(pending);
        setDialog({ type: 'login' });
        return;
      }
      listFailure(error, 'add');
    },
    [listFailure],
  );

  const addProducts = useCallback(
    async (recipeIds: readonly string[], productIds: readonly string[] | undefined, servings?: number) => {
      // Missing mode reads the server fridge: let a fridge edit that is still on its way land first.
      if (productIds === undefined) await whenFridgeIdle();
      const recipes = [...new Set(recipeIds)];
      return addItems({
        data: {
          recipeIds: recipes,
          ...(productIds !== undefined ? { productIds: [...new Set(productIds)] } : {}),
          // The API accepts servings only for exactly one recipe.
          ...(servings !== undefined && recipes.length === 1 ? { servings } : {}),
        },
      });
    },
    [addItems],
  );

  const addToList = useCallback(
    async (target: ShoppingListTarget): Promise<boolean> => {
      try {
        const result = await addProducts(target.recipeIds, target.productIds, target.servings);
        listAdded(result, {});
        return true;
      } catch (error) {
        listFailed(error, { kind: 'shoppingList', ...target });
        return false;
      }
    },
    [addProducts, listAdded, listFailed],
  );

  const save = useCallback(
    async (pending: PendingSave, can: CapabilitiesDto) => {
      try {
        let message: string;
        let dataCy: string;
        let listRecipeIds: readonly string[];
        switch (pending.kind) {
          case 'recipe':
            await saveRecipe({ recipeId: pending.recipeId });
            trackRecipeSaved('recipe');
            message = t('saved.recipeSaved');
            dataCy = 'saved-recipe-toast';
            listRecipeIds = [pending.recipeId];
            break;
          case 'menu': {
            if (!can.canSaveMenus) {
              setDialog({ type: 'upsell', feature: 'saveMenu' });
              return;
            }
            const [starterId, mainId, dessertId] = pending.recipeIds;
            await saveMenu({
              menuId: pending.menuId,
              data: { starterId, mainId, dessertId, theme: pending.theme },
            });
            trackRecipeSaved('menu');
            message = t('saved.menuSaved');
            dataCy = 'saved-menu-toast';
            listRecipeIds = pending.recipeIds;
            break;
          }
          case 'shoppingList':
            await addToList(pending);
            return;
          case 'fridge':
            // Free accounts get the upsell; paid ones name the new fridge (the dialog makes the request).
            setDialog(can.canSaveFridges ? { type: 'saveFridge' } : { type: 'upsell', feature: 'extraFridges' });
            return;
        }
        refreshDashboard();

        // The products the card said were missing go onto the shopping list in the same breath: one toast for both.
        // Missing mode: the server decides what to buy (fridge amounts subtracted, nothing dropped).
        if (!can.canUseShoppingList) {
          toast.show({ message, tone: 'success', 'data-cy': dataCy });
          return;
        }
        try {
          const result = await addProducts(listRecipeIds, undefined);
          if (result.added + result.updated + result.alreadyOnList === 0) {
            // Nothing to buy (everything is in the fridge): the plain save toast.
            toast.show({ message, tone: 'success', 'data-cy': dataCy });
            return;
          }
          listAdded(result, { saved: message });
        } catch (error) {
          // The save went through: keep its toast and report the list part on its own.
          toast.show({ message, tone: 'success', 'data-cy': dataCy });
          listFailed(error, pending);
        }
      } catch (error) {
        failed(error, pending);
      }
    },
    [addProducts, addToList, failed, listAdded, listFailed, refreshDashboard, saveMenu, saveRecipe, t, toast],
  );

  /** A guest is sent to the plans page with the reason and the way back (the current localized path). */
  const sendToPlans = useCallback(
    (reason: GateReason) => {
      void navigate(
        paths.pro(lang, {
          gate: reason,
          next: `${location.pathname}${location.search}${location.hash}`,
        }),
      );
    },
    [lang, location.hash, location.pathname, location.search, navigate],
  );

  const requestSave = useCallback(
    (pending: PendingSave) => {
      if (!signedIn) {
        // Remembered in memory: the login replays it after the guest comes back.
        rememberPendingSave(pending);
        sendToPlans('save');
        return;
      }
      void save(pending, capabilities);
    },
    [capabilities, save, sendToPlans, signedIn],
  );

  const unsave = useCallback(
    async (target: UnsaveTarget) => {
      try {
        if (target.kind === 'recipe') {
          await removeRecipe({ recipeId: target.recipeId });
          toast.show({
            message: t('saved.recipeRemoved'),
            tone: 'success',
            'data-cy': 'saved-recipe-toast',
            action: {
              label: t('common.undo'),
              onClick: () => {
                saveRecipe({ recipeId: target.recipeId }).then(refreshDashboard, (error: unknown) => {
                  failed(error, null);
                });
              },
            },
          });
        } else {
          await removeMenu({ menuId: target.menuId });
          const { restore } = target;
          toast.show({
            message: t('saved.menuRemoved'),
            tone: 'success',
            'data-cy': 'saved-menu-toast',
            ...(restore
              ? {
                  action: {
                    label: t('common.undo'),
                    onClick: () => {
                      saveMenu({ menuId: target.menuId, data: restore }).then(refreshDashboard, (error: unknown) => {
                        failed(error, null);
                      });
                    },
                  },
                }
              : {}),
          });
        }
        refreshDashboard();
      } catch (error) {
        failed(error, null);
      }
    },
    [failed, refreshDashboard, removeMenu, removeRecipe, saveMenu, saveRecipe, t, toast],
  );

  const requestAddToList = useCallback(
    async (target: ShoppingListTarget): Promise<boolean> => {
      if (!signedIn) {
        rememberPendingSave({ kind: 'shoppingList', ...target });
        sendToPlans('save');
        return false;
      }
      return addToList(target);
    },
    [addToList, sendToPlans, signedIn],
  );

  const requestLogin = useCallback(
    (reason: LoginReason) => {
      sendToPlans(reason);
    },
    [sendToPlans],
  );

  const requestUpsell = useCallback((feature: UpsellFeature) => {
    setDialog({ type: 'upsell', feature });
  }, []);

  const replayPendingSave = useCallback(
    (user: CurrentUserDto) => {
      const pending = takePendingSave();
      if (pending) void save(pending, user.capabilities);
    },
    [save],
  );

  const api = useMemo<SaveGateApi>(
    () => ({
      requestSave,
      requestAddToList,
      requestUnsave: (target) => {
        void unsave(target);
      },
      requestLogin,
      requestUpsell,
      replayPendingSave,
    }),
    [replayPendingSave, requestAddToList, requestLogin, requestSave, requestUpsell, unsave],
  );
  const close = () => {
    setDialog(null);
  };

  return (
    <SaveGateContext value={api}>
      {children}
      {/* Mounted only while open: a guest never gets this dialog (they go to the plans page), so no `save-gate` exists for them. */}
      <FridgeNameDialog mode="create" open={dialog?.type === 'saveFridge'} onClose={close} />
      {dialog === null || dialog.type === 'saveFridge' ? null : (
        <Modal
          open
          onClose={close}
          title={dialogTitle(t, dialog)}
          {...dialogDescription(t, dialog, limits)}
          icon={dialogIcon(dialog)}
          data-cy={dialog.type === 'upsell' ? 'pro-upsell' : 'save-gate'}
        >
          {dialog.type === 'upsell' ? (
            <div className={styles.actions}>
              <UpsellCta size="lg" block showPrice onClick={close} data-cy="pro-upsell-link" />
              <Button variant="ghost" size="md" block onClick={close} data-cy="pro-upsell-dismiss">
                {t('gate.notNow')}
              </Button>
            </div>
          ) : (
            <div className={styles.actions}>
              {/* The session ended: the account exists, so Log in is the main action. */}
              <ButtonLink to={paths.login(lang)} variant="primary" size="lg" block onClick={close} data-cy="save-gate-login">
                {t('gate.login')}
              </ButtonLink>
              <ButtonLink to={paths.signup(lang)} variant="outline" size="lg" block onClick={close} data-cy="save-gate-signup">
                {t('gate.createAccount')}
              </ButtonLink>
              <Button variant="ghost" size="md" block onClick={close} data-cy="save-gate-dismiss">
                {t('gate.notNow')}
              </Button>
            </div>
          )}
        </Modal>
      )}
    </SaveGateContext>
  );
}

/** The icon says what the dialog is about: printing, saving a menu, spinning, or the session. */
function dialogIcon(dialog: Dialog): ReactNode {
  if (dialog.type === 'login' || dialog.type === 'saveFridge') return <LockIcon size={24} />;
  if (dialog.feature === 'extraFridges') return <FridgeIcon size={24} />;
  if (dialog.feature === 'planner' || dialog.feature === 'plannerHorizon') return <CalendarIcon size={24} />;
  if (dialog.feature === 'cookbooks') return <BookIcon size={24} />;
  if (dialog.feature === 'savedRecipes') return <BookmarkIcon size={24} />;
  if (dialog.feature === 'smartBasket') return <CartIcon size={24} />;
  if (dialog.feature === 'print') return <PrintIcon size={24} />;
  if (dialog.feature === 'saveMenu') return <BookmarkIcon size={24} />;
  return <SpinIcon size={24} />;
}

type Translate = TFunction;

function dialogTitle(t: Translate, dialog: Dialog | null): string {
  if (dialog === null || dialog.type === 'saveFridge') return '';
  if (dialog.type === 'upsell') {
    if (dialog.feature === 'extraFridges') return t('upsell.extraFridgesTitle');
    if (dialog.feature === 'saveMenu') return t('upsell.saveMenuTitle');
    if (dialog.feature === 'planner') return t('upsell.plannerTitle');
    if (dialog.feature === 'plannerHorizon') return t('upsell.plannerHorizonTitle');
    if (dialog.feature === 'cookbooks') return t('upsell.cookbooksTitle');
    if (dialog.feature === 'savedRecipes') return t('upsell.savedRecipesTitle');
    if (dialog.feature === 'smartBasket') return t('upsell.smartBasketTitle');
    return dialog.feature === 'print' ? t('upsell.printTitle') : t('upsell.spinRecipesTitle');
  }
  return t('gate.title');
}

function dialogDescription(t: Translate, dialog: Dialog | null, limits: PlanLimits | undefined): { description?: string } {
  if (dialog === null || dialog.type === 'saveFridge') return {};
  if (dialog.type === 'upsell') {
    if (dialog.feature === 'print') return { description: t('upsell.printBody') };
    if (dialog.feature === 'smartBasket') return { description: t('upsell.smartBasketBody') };
    // The other texts print plan numbers: without the server's figures they are left out rather than shown as 0.
    if (limits === undefined) return {};
    if (dialog.feature === 'extraFridges')
      return { description: t('upsell.extraFridgesBody', compareParams(limits, 'extraFridges')) };
    if (dialog.feature === 'planner') return { description: t('upsell.plannerBody', compareParams(limits, 'plannerDaysAhead')) };
    if (dialog.feature === 'plannerHorizon') return { description: t('upsell.plannerHorizonBody', compareParams(limits, 'plannerDaysAhead')) };
    if (dialog.feature === 'cookbooks') return { description: t('upsell.cookbooksBody', compareParams(limits, 'cookbooks')) };
    if (dialog.feature === 'savedRecipes') return { description: t('upsell.savedRecipesBody', compareParams(limits, 'savedRecipes')) };
    if (dialog.feature === 'saveMenu')
      return {
        description: t('upsell.saveMenuBody', compareParams(limits, 'savedMenus')),
      };
    return {
      description: t('upsell.spinRecipesBody', compareParams(limits, 'spins')),
    };
  }
  return { description: t('gate.body') };
}
