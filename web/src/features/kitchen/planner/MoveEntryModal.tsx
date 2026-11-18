import { useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useUpdateMyMealPlanEntry } from '../../../api/generated/endpoints/me/me';
import type { MealPlanEntryDto } from '../../../api/generated/model/mealPlanEntryDto';
import type { MealSlot } from '../../../api/generated/model/mealSlot';
import { todayIso } from '../../../lib/dates';
import { Button } from '../../../ui/Button/Button';
import { DateInput } from '../../../ui/DateInput/DateInput';
import { Modal } from '../../../ui/Modal/Modal';
import { Select } from '../../../ui/Select/Select';
import { useToast } from '../../../ui/Toast/toastContext';
import { useCapabilities } from '../../auth/session';
import { useInvalidateKitchen } from '../kitchenData';
import styles from '../Kitchen.module.css';
import { useKitchenFailure } from '../useKitchenFailure';
import { addDays, MEAL_SLOTS } from './plannerDates';
import { ServingsField } from './ServingsField';

/** The sort key that puts an entry after the others of its day and slot (the API takes 0 to 10,000). */
const LAST_POSITION = 10_000;

export interface MoveEntryModalProps {
  entry: MealPlanEntryDto;
  /** Plain-text name of the planned recipe or menu. */
  title: string;
  onClose: () => void;
}

/** Moves a planned entry to another day or meal slot and/or changes its servings. */
export function MoveEntryModal({ entry, title, onClose }: MoveEntryModalProps) {
  const { t } = useTranslation();
  const toast = useToast();
  const invalidate = useInvalidateKitchen();
  const failed = useKitchenFailure();
  const { plannerDaysAhead } = useCapabilities();
  const update = useUpdateMyMealPlanEntry();
  const [date, setDate] = useState(entry.date);
  const [slot, setSlot] = useState<MealSlot>(entry.slot);
  const [servings, setServings] = useState<number | null>(entry.servings);
  const maxDate = plannerDaysAhead === null ? undefined : addDays(todayIso(), plannerDaysAhead);

  const onSubmit = (event: SyntheticEvent) => {
    event.preventDefault();
    if (date === '') return;
    const stays = date === entry.date && slot === entry.slot;
    update.mutate(
      { entryId: entry.id, data: { date, slot, position: stays ? entry.position : LAST_POSITION, servings } },
      {
        onSuccess: () => {
          invalidate('plan');
          toast.show({ message: t('kitchen.planner.moved', { title }), tone: 'success', 'data-cy': 'kitchen-planner-moved-toast' });
          onClose();
        },
        onError: failed,
      },
    );
  };

  return (
    <Modal
      open
      onClose={onClose}
      title={t('kitchen.planner.moveTitle')}
      description={t('kitchen.planner.moveLead', { title })}
      className={styles.dialog}
      data-cy="kitchen-planner-move"
    >
      <form className={styles.form} onSubmit={onSubmit} noValidate>
        <DateInput
          label={t('kitchen.planner.date')}
          value={date}
          onValueChange={setDate}
          {...(maxDate ? { max: maxDate } : {})}
          data-cy="kitchen-planner-move-date"
        />
        <Select
          label={t('kitchen.planner.slot')}
          value={slot}
          options={MEAL_SLOTS.map((value) => ({ value, label: t(`kitchen.slot.${value}`) }))}
          onChange={(event) => {
            const next = MEAL_SLOTS.find((value) => value === event.target.value);
            if (next !== undefined) setSlot(next);
          }}
          data-cy="kitchen-planner-move-slot"
        />
        <ServingsField value={servings} onChange={setServings} data-cy="kitchen-planner-move-servings" />
        <div className={styles.formActions}>
          <Button variant="ghost" size="lg" onClick={onClose} data-cy="kitchen-planner-move-cancel">
            {t('common.cancel')}
          </Button>
          <Button type="submit" variant="primary" size="lg" disabled={date === ''} loading={update.isPending} data-cy="kitchen-planner-move-submit">
            {t('kitchen.planner.moveSubmit')}
          </Button>
        </div>
      </form>
    </Modal>
  );
}
