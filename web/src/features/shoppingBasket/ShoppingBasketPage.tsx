import { useQueryClient } from '@tanstack/react-query';
import { useCallback, useMemo, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, useLocation } from 'react-router';
import { useIsBootstrapping, useIsSignedIn } from '../../api/authToken';
import {
  getGetShoppingBasketQueryKey,
  getListShopRetailersQueryKey,
  useGetShoppingBasket,
  useListShopRetailers,
  useSetShoppingPreference,
} from '../../api/generated/endpoints/me/me';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { CartIcon, ChevronLeftIcon, LockIcon } from '../../ui/Icon/icons';
import { LockedFeature } from '../../ui/LockedFeature/LockedFeature';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { useToast } from '../../ui/Toast/toastContext';
import { WizardProgress } from '../../ui/WizardProgress/WizardProgress';
import { useCapabilities, useCapabilitiesPending } from '../auth/session';
import { useSaveGate } from '../auth/saveGateContext';
import { UpsellCta } from '../pro/UpsellPrompt';
import { basketErrorKind, isIncluded } from './basketModel';
import { ChooseShop } from './ChooseShop';
import { HandOff } from './HandOff';
import { ReviewBasket } from './ReviewBasket';
import styles from './ShoppingBasket.module.css';

type Step = 'choose' | 'review' | 'handoff';
const STEP_ORDER: readonly Step[] = ['choose', 'review', 'handoff'];

function PageSkeleton({ label }: { label: string }) {
  return (
    <SkeletonGroup label={label} className={styles.page} data-cy="shopping-basket-loading">
      <Skeleton shape="heading" width="md" />
      <Skeleton shape="block" />
    </SkeletonGroup>
  );
}

/**
 * `/:lang/shopping-list/shop`: hand the unchecked products of the shopping list to a shop. Pro and above. The page never
 * orders or pays, never ticks or removes a list item and never touches the fridge: it only prepares links and text.
 */
export function ShoppingBasketPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const location = useLocation();
  const signedIn = useIsSignedIn();
  const bootstrapping = useIsBootstrapping();
  const pending = useCapabilitiesPending();
  const { canUseSmartBasket, smartBasketEnabled } = useCapabilities();

  if (bootstrapping || pending) return <PageSkeleton label={t('common.loading')} />;
  if (!signedIn) {
    const next = encodeURIComponent(`${location.pathname}${location.search}`);
    return <Navigate to={`${paths.login(lang)}?next=${next}`} replace />;
  }
  if (!smartBasketEnabled) {
    return (
      <div className={styles.page} data-cy="shopping-basket-page">
        <Unavailable kind="disabled" onUpsell={noop} />
      </div>
    );
  }
  if (!canUseSmartBasket) {
    return (
      <div className={styles.page} data-cy="shopping-basket-page">
        <LockedFeature
          size="page"
          headingLevel="h1"
          icon={<LockIcon size={26} />}
          title={t('shoppingBasket.locked.title')}
          body={t('shoppingBasket.locked.body')}
          actions={
            <>
              <UpsellCta plan="pro" showPrice data-cy="shopping-basket-locked-pro" />
              <ButtonLink to={paths.shoppingList(lang)} variant="outline" size="lg" data-cy="shopping-basket-locked-back">
                {t('shoppingBasket.backToList')}
              </ButtonLink>
            </>
          }
          data-cy="shopping-basket-locked"
        />
      </div>
    );
  }
  return <BasketWizard />;
}

function BasketWizard() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const { requestUpsell } = useSaveGate();
  const headingRef = useRef<HTMLHeadingElement>(null);

  const [step, setStep] = useState<Step>('choose');
  const [country, setCountry] = useState<string | undefined>(undefined);
  const [picked, setPicked] = useState<string | null>(null);
  const [remember, setRemember] = useState(false);
  const [shop, setShop] = useState<string | null>(null);
  const [overrides, setOverrides] = useState<ReadonlyMap<string, boolean>>(() => new Map());
  const [edits, setEdits] = useState<ReadonlyMap<string, string>>(() => new Map());

  const retailers = useListShopRetailers(country === undefined ? {} : { country }, {
    query: { staleTime: 60_000, queryKey: [...getListShopRetailersQueryKey(country === undefined ? {} : { country }), lang] },
  });
  const basket = useGetShoppingBasket(
    { retailer: shop ?? '' },
    { query: { enabled: shop !== null, staleTime: 0, queryKey: [...getGetShoppingBasketQueryKey({ retailer: shop ?? '' }), lang] } },
  );
  const savePreference = useSetShoppingPreference();

  const data = retailers.data;
  const preferred = data?.preferredRetailerCode ?? null;
  const chosen =
    picked !== null && data?.retailers.some((retailer) => retailer.code === picked)
      ? picked
      : preferred !== null && data?.retailers.some((retailer) => retailer.code === preferred)
        ? preferred
        : null;

  const go = useCallback((next: Step) => {
    setStep(next);
    // The heading is the new step's start: keyboard and screen-reader users land there.
    requestAnimationFrame(() => headingRef.current?.focus());
  }, []);

  const toChoose = () => {
    go('choose');
  };

  const onContinueChoose = () => {
    if (chosen === null) return;
    if (chosen !== shop) {
      setOverrides(new Map());
      setEdits(new Map());
    }
    setShop(chosen);
    if (remember && chosen !== preferred) {
      savePreference.mutate(
        { data: { retailerCode: chosen } },
        {
          onSuccess: () => {
            void queryClient.invalidateQueries({ queryKey: getListShopRetailersQueryKey() });
          },
          onError: () => {
            toast.show({ message: t('shoppingBasket.choose.rememberFailed'), tone: 'error', 'data-cy': 'shopping-basket-error-toast' });
          },
        },
      );
    }
    go('review');
  };

  const include = useCallback((productId: string, included: boolean) => {
    setOverrides((previous) => new Map(previous).set(productId, included));
  }, []);
  const editTerm = useCallback((productId: string, term: string | null) => {
    setEdits((previous) => {
      const next = new Map(previous);
      if (term === null) next.delete(productId);
      else next.set(productId, term);
      return next;
    });
  }, []);

  const picks = useMemo(() => basket.data?.items.filter((item) => isIncluded(item, overrides)) ?? [], [basket.data, overrides]);

  const stepIndex = STEP_ORDER.indexOf(step);
  const steps = [
    { id: 'choose', label: t('shoppingBasket.steps.choose') },
    { id: 'review', label: t('shoppingBasket.steps.review') },
    { id: 'handoff', label: t('shoppingBasket.steps.handoff') },
  ];

  let body;
  if (step === 'choose') {
    if (retailers.isPending) body = <PageSkeleton label={t('common.loading')} />;
    else if (retailers.isError) {
      const kind = basketErrorKind(retailers.error);
      body = kind === 'requiresPro' || kind === 'disabled' ? <Unavailable kind={kind} onUpsell={() => { requestUpsell('smartBasket'); }} /> : (
        <QueryErrorView error={retailers.error} onRetry={() => { void retailers.refetch(); }} />
      );
    } else {
      body = (
        <ChooseShop
          data={retailers.data}
          chosen={chosen}
          remember={remember}
          busy={savePreference.isPending}
          onCountry={(next) => {
            setCountry(next);
            setPicked(null);
          }}
          onChoose={setPicked}
          onRemember={setRemember}
          onContinue={onContinueChoose}
        />
      );
    }
  } else if (basket.isPending) body = <PageSkeleton label={t('common.loading')} />;
  else if (basket.isError) {
    const kind = basketErrorKind(basket.error);
    if (kind === 'notFound') {
      body = (
        <section className={styles.panel} role="alert" data-cy="shopping-basket-shop-gone">
          <p>{t('shoppingBasket.shopGone')}</p>
          <div className={styles.actions}>
            <Button variant="primary" size="lg" onClick={toChoose} data-cy="shopping-basket-shop-gone-back">
              {t('shoppingBasket.review.chooseAnother')}
            </Button>
          </div>
        </section>
      );
    } else if (kind === 'requiresPro' || kind === 'disabled') {
      body = <Unavailable kind={kind} onUpsell={() => { requestUpsell('smartBasket'); }} />;
    } else {
      body = <QueryErrorView error={basket.error} onRetry={() => { void basket.refetch(); }} />;
    }
  } else if (step === 'review') {
    body = (
      <ReviewBasket
        basket={basket.data}
        overrides={overrides}
        edits={edits}
        onInclude={include}
        onTerm={editTerm}
        onBack={toChoose}
        onContinue={() => {
          go('handoff');
        }}
      />
    );
  } else {
    body = (
      <HandOff
        basket={basket.data}
        items={picks}
        edits={edits}
        onBack={() => {
          go('review');
        }}
      />
    );
  }

  return (
    <div className={styles.page} data-cy="shopping-basket-page">
      <div className={styles.head}>
        <h1 ref={headingRef} tabIndex={-1} className={styles.title} data-cy="shopping-basket-title">
          {t('shoppingBasket.title')}
        </h1>
        <p className={styles.lead}>{t('shoppingBasket.lead')}</p>
      </div>
      <WizardProgress steps={steps} current={stepIndex} label={t('shoppingBasket.steps.label')} data-cy="shopping-basket-steps" />
      {body}
      <ButtonLink to={paths.shoppingList(lang)} variant="ghost" size="md" iconStart={<ChevronLeftIcon size={16} />} data-cy="shopping-basket-to-list">
        {t('shoppingBasket.backToList')}
      </ButtonLink>
    </div>
  );
}

function noop() {
  // The disabled notice has no action.
}

function Unavailable({ kind, onUpsell }: { kind: 'requiresPro' | 'disabled'; onUpsell: () => void }) {
  const { t } = useTranslation();
  return (
    <section className={styles.panel} role="alert" data-cy={kind === 'requiresPro' ? 'shopping-basket-requires-pro' : 'shopping-basket-disabled'}>
      <p>{t(kind === 'requiresPro' ? 'shoppingBasket.locked.body' : 'shoppingBasket.disabled')}</p>
      {kind === 'requiresPro' ? (
        <div className={styles.actions}>
          <Button variant="primary" size="lg" iconStart={<CartIcon size={18} />} onClick={onUpsell} data-cy="shopping-basket-see-plans">
            {t('upsell.cta')}
          </Button>
        </div>
      ) : null}
    </section>
  );
}
