import { useTranslation } from 'react-i18next';
import { todayIso } from '../../lib/dates';
import { firstPlanWith, usePlanLimitsOrUndefined } from '../../lib/planLimits';
import { Button } from '../../ui/Button/Button';
import { CalendarIcon } from '../../ui/Icon/icons';
import { useCapabilities } from '../auth/session';
import { UpsellCta } from '../pro/UpsellPrompt';
import { startOfWeek, addDays } from '../kitchen/planner/plannerDates';
import { usePlanToShoppingList } from '../kitchen/planner/usePlanToShoppingList';
import styles from './ShoppingPage.module.css';

/** "Fill it from your planner": adds this week's planned meals to the list. Locked, with the plan that has it, when the plan has no planner. */
export function FillFromPlannerCard() {
  const { t } = useTranslation();
  const { canUsePlanner } = useCapabilities();
  const offer = firstPlanWith(usePlanLimitsOrUndefined(), 'plannerDaysAhead');
  const toList = usePlanToShoppingList();

  const addWeek = () => {
    const from = startOfWeek(todayIso());
    toList.run({ from, to: addDays(from, 6) });
  };

  return (
    <section className={styles.card} data-cy="shopping-list-fill">
      <h2 className={styles.cardTitle}>{t('shoppingList.fillTitle')}</h2>
      {canUsePlanner ? (
        <>
          <p className={styles.cardBody}>{t('shoppingList.fillBody')}</p>
          <Button variant="outline" size="md" block iconStart={<CalendarIcon size={18} />} loading={toList.pending} onClick={addWeek} data-cy="shopping-list-fill-planner">
            {t('shoppingList.fillCta')}
          </Button>
        </>
      ) : (
        <>
          {offer ? <p className={styles.cardBody}>{t('shoppingList.fillLocked', { plan: t(`upsell.planName.${offer.plan}`) })}</p> : null}
          {offer ? <UpsellCta plan={offer.plan} showPrice size="md" data-cy="shopping-list-fill-locked-pro" /> : null}
        </>
      )}
    </section>
  );
}
