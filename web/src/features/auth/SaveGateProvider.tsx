import { useQueryClient } from '@tanstack/react-query';
import type { TFunction } from 'i18next';
import { useCallback, useMemo, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useIsSignedIn } from '../../api/authToken';
import {
  getGetDashboardQueryKey,
  useRemoveSavedMenu,
  useRemoveSavedRecipe,
  useSaveMenu,
  useSaveRecipe,
} from '../../api/generated/endpoints/me/me';
import type { CapabilitiesDto } from '../../api/generated/model/capabilitiesDto';
import type { CurrentUserDto } from '../../api/generated/model/currentUserDto';
import { isApiError } from '../../api/problem';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { BookmarkIcon, SpinIcon } from '../../ui/Icon/icons';
import { Modal } from '../../ui/Modal/Modal';
import { useToast } from '../../ui/Toast/toastContext';
import styles from './SaveGate.module.css';
import {
  rememberPendingSave,
  SaveGateContext,
  takePendingSave,
  type LoginReason,
  type PendingSave,
  type SaveGateApi,
  type UnsaveTarget,
  type UpsellFeature,
} from './saveGateContext';
import { useCapabilities } from './session';

type Dialog = { type: 'login'; reason: LoginReason } | { type: 'upsell'; feature: UpsellFeature };

/**
 * Screen 4: the "Log in to save" modal (Create free account, Log in, Not now), plus the real saves for
 * signed-in users and the Pro upsell modal. Pages reach it through useSaveGate().
 */
export function SaveGateProvider({ children }: { children: ReactNode }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const capabilities = useCapabilities();
  const toast = useToast();
  const queryClient = useQueryClient();
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const { mutateAsync: saveRecipe } = useSaveRecipe();
  const { mutateAsync: removeRecipe } = useRemoveSavedRecipe();
  const { mutateAsync: saveMenu } = useSaveMenu();
  const { mutateAsync: removeMenu } = useRemoveSavedMenu();

  const failed = useCallback(
    (error: unknown, pending: PendingSave | null) => {
      if (isApiError(error)) {
        if (error.status === 401) {
          // The session is gone (refresh failed): ask to log in again and keep the request.
          rememberPendingSave(pending);
          setDialog({ type: 'login', reason: 'save' });
          return;
        }
        if (error.status === 409 && error.problem.code === 'saved-limit-reached') {
          toast.show({
            message: t('saved.limitReached'),
            tone: 'info',
            durationMs: 9000,
            action: { label: t('saved.limitAction'), to: paths.pro(lang) },
            'data-cy': 'saved-limit-toast',
          });
          return;
        }
        if (error.status === 403 && pending?.kind === 'menu') {
          setDialog({ type: 'upsell', feature: 'saveMenu' });
          return;
        }
        if (error.status === 404) {
          toast.show({ message: t('saved.notListed'), tone: 'error', 'data-cy': 'saved-error' });
          return;
        }
        if (error.kind === 'network') {
          toast.show({ message: t('errors.network'), tone: 'error', 'data-cy': 'saved-error' });
          return;
        }
      }
      toast.show({ message: t('errors.generic'), tone: 'error', 'data-cy': 'saved-error' });
    },
    [lang, t, toast],
  );

  const refreshDashboard = useCallback(() => {
    void queryClient.invalidateQueries({ queryKey: getGetDashboardQueryKey() });
  }, [queryClient]);

  const save = useCallback(
    async (pending: PendingSave, can: CapabilitiesDto) => {
      try {
        switch (pending.kind) {
          case 'recipe':
            await saveRecipe({ recipeId: pending.recipeId });
            toast.show({ message: t('saved.recipeSaved'), tone: 'success', 'data-cy': 'saved-recipe-toast' });
            break;
          case 'menu': {
            if (!can.canSaveMenus) {
              setDialog({ type: 'upsell', feature: 'saveMenu' });
              return;
            }
            const [starterId, mainId, dessertId] = pending.recipeIds;
            await saveMenu({ menuId: pending.menuId, data: { starterId, mainId, dessertId, theme: pending.theme } });
            toast.show({ message: t('saved.menuSaved'), tone: 'success', 'data-cy': 'saved-menu-toast' });
            break;
          }
          case 'fridgeList':
            // The product-list endpoints are not part of this release.
            toast.show({ message: t('gate.notYet'), tone: 'info', 'data-cy': 'gate-not-yet' });
            return;
        }
        refreshDashboard();
      } catch (error) {
        failed(error, pending);
      }
    },
    [failed, refreshDashboard, saveMenu, saveRecipe, t, toast],
  );

  const requestSave = useCallback(
    (pending: PendingSave) => {
      if (!signedIn) {
        rememberPendingSave(pending);
        setDialog({ type: 'login', reason: 'save' });
        return;
      }
      void save(pending, capabilities);
    },
    [capabilities, save, signedIn],
  );

  const unsave = useCallback(
    async (target: UnsaveTarget) => {
      try {
        if (target.kind === 'recipe') {
          await removeRecipe({ recipeId: target.recipeId });
          toast.show({ message: t('saved.recipeRemoved'), tone: 'success', 'data-cy': 'saved-recipe-toast' });
        } else {
          await removeMenu({ menuId: target.menuId });
          toast.show({ message: t('saved.menuRemoved'), tone: 'success', 'data-cy': 'saved-menu-toast' });
        }
        refreshDashboard();
      } catch (error) {
        failed(error, null);
      }
    },
    [failed, refreshDashboard, removeMenu, removeRecipe, t, toast],
  );

  const requestLogin = useCallback((reason: LoginReason) => {
    setDialog({ type: 'login', reason });
  }, []);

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
      requestUnsave: (target) => {
        void unsave(target);
      },
      requestLogin,
      requestUpsell,
      replayPendingSave,
    }),
    [replayPendingSave, requestLogin, requestSave, requestUpsell, unsave],
  );
  const close = () => {
    setDialog(null);
  };

  return (
    <SaveGateContext value={api}>
      {children}
      <Modal
        open={dialog !== null}
        onClose={close}
        title={dialogTitle(t, dialog)}
        {...dialogDescription(t, dialog)}
        icon={dialog?.type === 'login' && dialog.reason === 'save' ? <BookmarkIcon size={24} /> : <SpinIcon size={24} />}
        data-cy={dialog?.type === 'upsell' ? 'pro-upsell' : 'save-gate'}
      >
        {dialog?.type === 'upsell' ? (
          <div className={styles.actions}>
            <ButtonLink to={paths.pro(lang)} variant="primary" size="lg" block onClick={close} data-cy="pro-upsell-link">
              {t('upsell.cta')}
            </ButtonLink>
            <Button variant="ghost" size="md" block onClick={close} data-cy="pro-upsell-dismiss">
              {t('gate.notNow')}
            </Button>
          </div>
        ) : (
          <div className={styles.actions}>
            <ButtonLink to={paths.signup(lang)} variant="primary" size="lg" block onClick={close} data-cy="save-gate-signup">
              {t('gate.createAccount')}
            </ButtonLink>
            <ButtonLink to={paths.login(lang)} variant="outline" size="lg" block onClick={close} data-cy="save-gate-login">
              {t('gate.login')}
            </ButtonLink>
            <Button variant="ghost" size="md" block onClick={close} data-cy="save-gate-dismiss">
              {t('gate.notNow')}
            </Button>
          </div>
        )}
      </Modal>
    </SaveGateContext>
  );
}

type Translate = TFunction;

function dialogTitle(t: Translate, dialog: Dialog | null): string {
  if (dialog === null) return '';
  if (dialog.type === 'upsell') return dialog.feature === 'saveMenu' ? t('upsell.saveMenuTitle') : t('upsell.spinRecipesTitle');
  return dialog.reason === 'spin' ? t('gate.spinTitle') : t('gate.title');
}

function dialogDescription(t: Translate, dialog: Dialog | null): { description?: string } {
  if (dialog === null) return {};
  if (dialog.type === 'upsell') {
    return { description: dialog.feature === 'saveMenu' ? t('upsell.saveMenuBody') : t('upsell.spinRecipesBody') };
  }
  return { description: dialog.reason === 'spin' ? t('gate.spinBody') : t('gate.body') };
}
