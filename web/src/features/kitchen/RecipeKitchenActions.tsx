import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { KitchenTargetKind } from '../../api/generated/model/kitchenTargetKind';
import { MealSlot } from '../../api/generated/model/mealSlot';
import { todayIso } from '../../lib/dates';
import { Button } from '../../ui/Button/Button';
import { useCapabilities } from '../auth/session';
import { AddToCookbookModal } from './cookbooks/AddToCookbookModal';
import { AddEntryModal } from './planner/AddEntryModal';

export interface RecipeKitchenActionsProps {
  recipeId: string;
  /** Plain-text recipe title. */
  title: string;
  className?: string;
}

/** "Add to cookbook" and "Plan it" for a saved recipe, shown only on plans that include them. */
export function RecipeKitchenActions({ recipeId, title, className }: RecipeKitchenActionsProps) {
  const { t } = useTranslation();
  const { canUseCookbooks, canUsePlanner } = useCapabilities();
  const [dialog, setDialog] = useState<'cookbook' | 'plan' | null>(null);
  if (!canUseCookbooks && !canUsePlanner) return null;
  const target = { kind: KitchenTargetKind.recipe, id: recipeId, title };
  const close = () => {
    setDialog(null);
  };

  return (
    <>
      {canUseCookbooks ? (
        <Button
          variant="outline"
          size="sm"
          className={className}
          aria-label={t('kitchen.recipe.addToCookbookAria', { title })}
          onClick={() => {
            setDialog('cookbook');
          }}
          data-cy="kitchen-recipe-add-to-cookbook"
        >
          {t('kitchen.recipe.addToCookbook')}
        </Button>
      ) : null}
      {canUsePlanner ? (
        <Button
          variant="outline"
          size="sm"
          className={className}
          aria-label={t('kitchen.recipe.planAria', { title })}
          onClick={() => {
            setDialog('plan');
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
