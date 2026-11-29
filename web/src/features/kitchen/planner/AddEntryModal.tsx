import { useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { trackMealPlanCreated } from '../../../analytics/events';
import { useAddMyMealPlanEntry } from '../../../api/generated/endpoints/me/me';
import type { KitchenTargetKind } from '../../../api/generated/model/kitchenTargetKind';
import type { MealSlot } from '../../../api/generated/model/mealSlot';
import { paths } from '../../../app/paths';
import { useLanguage } from '../../../i18n/useLanguage';
import { Button } from '../../../ui/Button/Button';
import { DateInput } from '../../../ui/DateInput/DateInput';
import { Modal } from '../../../ui/Modal/Modal';
import { Select } from '../../../ui/Select/Select';
import { TimeInput } from '../../../ui/TimeInput/TimeInput';
import { useToast } from '../../../ui/Toast/toastContext';
import { ItemPicker } from '../ItemPicker';
import { useInvalidateKitchen } from '../kitchenData';
import styles from '../Kitchen.module.css';
import { useKitchenFailure } from '../useKitchenFailure';
import { usePickables, type PickItem } from '../usePickables';
import { isApiError } from '../../../api/problem';
import { useSaveGate } from '../../auth/saveGateContext';
import { PlannerHorizonNotice } from './PlannerHorizonNotice';
import { isBeyondHorizon, useLastPlannable } from './plannerHorizon';
import { MEAL_SLOTS, suggestSlot, toApiTime } from './plannerDates';
import { ServingsField } from './ServingsField';

export interface PlanTarget {
  kind: KitchenTargetKind;
  id: string;
  /** Plain-text name. */
  title: string;
}

export interface AddEntryModalProps {
  /** `yyyy-MM-dd` the date field starts on. */
  date: string;
  slot: MealSlot;
  /** A recipe or menu chosen beforehand ("Plan it"); none shows the picker. */
  target?: PlanTarget;
  onClose: () => void;
}

/** Plans a recipe or menu on a day and meal slot, with optional servings. */
export function AddEntryModal({ date: startDate, slot: startSlot, target, onClose }: AddEntryModalProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const invalidate = useInvalidateKitchen();
  const failed = useKitchenFailure();
  const { requestUpsell } = useSaveGate();
  const lastPlannable = useLastPlannable();
  const add = useAddMyMealPlanEntry();
  const pickables = usePickables({ menus: true });
  const [picked, setPicked] = useState<PickItem | null>(null);
  const [date, setDate] = useState(startDate);
  const [slot, setSlot] = useState<MealSlot>(startSlot);
  const [time, setTime] = useState('');
  const [slotChosen, setSlotChosen] = useState(false);
  const [servings, setServings] = useState<number | null>(null);
  const [submitted, setSubmitted] = useState(false);
  const beyond = isBeyondHorizon(date, lastPlannable);
  const chosen = target ?? picked;

  const dateError = submitted && date === '' ? t('kitchen.planner.dateRequired') : undefined;
  const pickError = submitted && chosen === null ? t('kitchen.planner.pickRequired') : undefined;

  const onSubmit = (event: SyntheticEvent) => {
    event.preventDefault();
    setSubmitted(true);
    if (chosen === null || date === '' || beyond) return;
    add.mutate(
      { data: { date, slot, target: { kind: chosen.kind, id: chosen.id }, servings, time: toApiTime(time) } },
      {
        onSuccess: () => {
          trackMealPlanCreated();
          invalidate('plan');
          toast.show({
            message: t('kitchen.planner.added', { title: chosen.title }),
            tone: 'success',
            action: { label: t('kitchen.planner.viewPlan'), to: `${paths.kitchen(lang, 'planner')}&view=day&date=${date}` },
            'data-cy': 'kitchen-planner-added-toast',
          });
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
      title={t('kitchen.planner.addTitle')}
      description={target ? t('kitchen.planner.addLeadTarget', { title: target.title }) : t('kitchen.planner.addLead')}
      className={styles.dialog}
      data-cy="kitchen-planner-add"
    >
      <form className={styles.form} onSubmit={onSubmit} noValidate>
        {target ? null : (
          <section className={styles.section}>
            <ItemPicker
              items={pickables.items}
              mode="single"
              selected={new Set(picked ? [picked.key] : [])}
              onToggle={setPicked}
              loading={pickables.isLoading}
              filterLabel={t('kitchen.picker.filterAll')}
              emptyText={t('kitchen.picker.noItems')}
              data-cy="kitchen-planner-add-picker"
            />
            {pickError ? (
              <p className={styles.error} data-cy="kitchen-planner-add-pick-error">
                {pickError}
              </p>
            ) : null}
          </section>
        )}
        <DateInput
          label={t('kitchen.planner.date')}
          value={date}
          onValueChange={setDate}
          data-cy="kitchen-planner-add-date"
        />
        {beyond ? <PlannerHorizonNotice /> : null}
        {dateError ? <p className={styles.error}>{dateError}</p> : null}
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
          data-cy="kitchen-planner-add-slot"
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
        <ServingsField value={servings} onChange={setServings} data-cy="kitchen-planner-add-servings" />
        <div className={styles.formActions}>
          <Button variant="ghost" size="lg" onClick={onClose} data-cy="kitchen-planner-add-cancel">
            {t('common.cancel')}
          </Button>
          <Button type="submit" variant="primary" size="lg" disabled={beyond} loading={add.isPending} data-cy="kitchen-planner-add-submit">
            {t('kitchen.planner.addSubmit')}
          </Button>
        </div>
      </form>
    </Modal>
  );
}
