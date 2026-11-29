import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useIsSignedIn } from '../../api/authToken';
import { KitchenTargetKind } from '../../api/generated/model/kitchenTargetKind';
import { MealSlot } from '../../api/generated/model/mealSlot';
import { todayIso } from '../../lib/dates';
import { Button } from '../../ui/Button/Button';
import { BookIcon, CalendarIcon } from '../../ui/Icon/icons';
import { useSaveGate } from '../auth/saveGateContext';
import { useCapabilities, useCapabilitiesPending } from '../auth/session';
import { AddToCookbookModal } from './cookbooks/AddToCookbookModal';
import { AddEntryModal } from './planner/AddEntryModal';

export interface RecipeKitchenActionsProps {
  recipeId: string;
  /** Plain-text recipe title. */
  title: string;
  className?: string;
  /**
   * `page` (the recipe page): both buttons always show, with icons, the size of Save and Print; a guest is sent to log in
   * and a plan without the feature gets the upgrade prompt. `compact` (dashboard rows): small buttons, only for the
   * features the plan includes.
   */
  variant?: 'page' | 'compact';
}

/** "Add to cookbook" and "Plan it" for a recipe. Neither needs the recipe to be saved first. */
export function RecipeKitchenActions({ recipeId, title, className, variant = 'compact' }: RecipeKitchenActionsProps) {
  const { t } = useTranslation();
  const signedIn = useIsSignedIn();
  const { requestLogin, requestUpsell } = useSaveGate();
  const { canUseCookbooks, canUsePlanner } = useCapabilities();
  // Signed in but GET /me has not answered: the capabilities are the guest defaults, so no upsell may be decided yet.
  const loading = useCapabilitiesPending();
  const [dialog, setDialog] = useState<'cookbook' | 'plan' | null>(null);
  const page = variant === 'page';
  const showCookbook = page || canUseCookbooks;
  const showPlan = page || canUsePlanner;
  if (!showCookbook && !showPlan) return null;
  const target = { kind: KitchenTargetKind.recipe, id: recipeId, title };
  const close = () => {
    setDialog(null);
  };
  const open = (which: 'cookbook' | 'plan', allowed: boolean) => {
    if (loading) return;
    if (!signedIn) requestLogin('save');
    else if (!allowed) requestUpsell(which === 'cookbook' ? 'cookbooks' : 'planner');
    else setDialog(which);
  };

  return (
    <>
      {showCookbook ? (
        <Button
          variant="outline"
          size={page ? 'lg' : 'sm'}
          {...(page ? { iconStart: <BookIcon size={18} /> } : {})}
          className={className}
          aria-busy={loading || undefined}
          disabled={loading}
          aria-label={t('kitchen.recipe.addToCookbookAria', { title })}
          onClick={() => {
            open('cookbook', canUseCookbooks);
          }}
          data-cy="kitchen-recipe-add-to-cookbook"
        >
          {t('kitchen.recipe.addToCookbook')}
        </Button>
      ) : null}
      {showPlan ? (
        <Button
          variant="outline"
          size={page ? 'lg' : 'sm'}
          {...(page ? { iconStart: <CalendarIcon size={18} /> } : {})}
          className={className}
          aria-busy={loading || undefined}
          disabled={loading}
          aria-label={t('kitchen.recipe.planAria', { title })}
          onClick={() => {
            open('plan', canUsePlanner);
          }}
          data-cy="kitchen-recipe-plan"
        >
          {t('kitchen.recipe.plan')}
        </Button>
      ) : null}
      {dialog === 'cookbook' ? <AddToCookbookModal target={target} onClose={close} /> : null}
      {dialog === 'plan' ? <AddEntryModal date={todayIso()} slot={MealSlot.dinner} target={target} onClose={close} /> : null}
    </>
  );
}
