import { useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useUpdateMyMealPlanEntry } from '../../../api/generated/endpoints/me/me';
import type { MealPlanEntryDto } from '../../../api/generated/model/mealPlanEntryDto';
import type { MealSlot } from '../../../api/generated/model/mealSlot';
import { Button } from '../../../ui/Button/Button';
import { DateInput } from '../../../ui/DateInput/DateInput';
import { Modal } from '../../../ui/Modal/Modal';
import { Select } from '../../../ui/Select/Select';
import { TimeInput } from '../../../ui/TimeInput/TimeInput';
import { useToast } from '../../../ui/Toast/toastContext';
import { useInvalidateKitchen } from '../kitchenData';
import styles from '../Kitchen.module.css';
import { useKitchenFailure } from '../useKitchenFailure';
import { isApiError } from '../../../api/problem';
import { useSaveGate } from '../../auth/saveGateContext';
import { PlannerHorizonNotice } from './PlannerHorizonNotice';
import { isBeyondHorizon, useLastPlannable } from './plannerHorizon';
import { MEAL_SLOTS, suggestSlot, toApiTime, toTimeFieldValue } from './plannerDates';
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
  const { requestUpsell } = useSaveGate();
  const lastPlannable = useLastPlannable();
  const update = useUpdateMyMealPlanEntry();
  const [date, setDate] = useState(entry.date);
  const [slot, setSlot] = useState<MealSlot>(entry.slot);
  const [time, setTime] = useState(toTimeFieldValue(entry.time));
  const [slotChosen, setSlotChosen] = useState(false);
  const [servings, setServings] = useState<number | null>(entry.servings);
  const beyond = isBeyondHorizon(date, lastPlannable);

  const onSubmit = (event: SyntheticEvent) => {
    event.preventDefault();
    if (date === '' || beyond) return;
    const stays = date === entry.date && slot === entry.slot;
    update.mutate(
      { entryId: entry.id, data: { date, slot, position: stays ? entry.position : LAST_POSITION, servings, time: toApiTime(time) } },
      {
        onSuccess: () => {
          invalidate('plan');
          toast.show({ message: t('kitchen.planner.moved', { title }), tone: 'success', 'data-cy': 'kitchen-planner-moved-toast' });
          onClose();
        },
        onError: (error: unknown) => {
          if (isApiError(error) && error.status === 409 && error.problem.code === 'planner-horizon-exceeded') {
            onClose();
            requestUpsell('plannerHorizon');
          } else failed(error);
        },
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
          data-cy="kitchen-planner-move-date"
        />
        {beyond ? <PlannerHorizonNotice /> : null}
        <Select
          label={t('kitchen.planner.slot')}
          value={slot}
          options={MEAL_SLOTS.map((value) => ({ value, label: t(`kitchen.slot.${value}`) }))}
          onChange={(event) => {
            const next = MEAL_SLOTS.find((value) => value === event.target.value);
            if (next === undefined) return;
            setSlot(next);
            setSlotChosen(true);
          }}
          data-cy="kitchen-planner-move-slot"
        />
        <TimeInput
          label={t('kitchen.planner.time')}
          hint={t('kitchen.planner.timeHint')}
          value={time}
          onValueChange={(value) => {
            setTime(value);
            const suggested = suggestSlot(value);
            if (!slotChosen && suggested !== null) setSlot(suggested);
          }}
          data-cy="kitchen-plan-time"
        />
        <ServingsField value={servings} onChange={setServings} data-cy="kitchen-planner-move-servings" />
        <div className={styles.formActions}>
          <Button variant="ghost" size="lg" onClick={onClose} data-cy="kitchen-planner-move-cancel">
            {t('common.cancel')}
          </Button>
          <Button type="submit" variant="primary" size="lg" disabled={date === '' || beyond} loading={update.isPending} data-cy="kitchen-planner-move-submit">
            {t('kitchen.planner.moveSubmit')}
          </Button>
        </div>
      </form>
    </Modal>
  );
}
