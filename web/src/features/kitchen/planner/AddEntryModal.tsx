import { useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { trackMealPlanCreated } from '../../../analytics/events';
import { useAddMyMealPlanEntry } from '../../../api/generated/endpoints/me/me';
import type { KitchenTargetKind } from '../../../api/generated/model/kitchenTargetKind';
import type { MealSlot } from '../../../api/generated/model/mealSlot';
import { paths } from '../../../app/paths';
import { useLanguage } from '../../../i18n/useLanguage';
import { todayIso } from '../../../lib/dates';
import { Button } from '../../../ui/Button/Button';
import { DateInput } from '../../../ui/DateInput/DateInput';
import { Modal } from '../../../ui/Modal/Modal';
import { Select } from '../../../ui/Select/Select';
import { useToast } from '../../../ui/Toast/toastContext';
import { useCapabilities } from '../../auth/session';
import { ItemPicker } from '../ItemPicker';
import { useInvalidateKitchen } from '../kitchenData';
import styles from '../Kitchen.module.css';
import { useKitchenFailure } from '../useKitchenFailure';
import { usePickables, type PickItem } from '../usePickables';
import { addDays, MEAL_SLOTS } from './plannerDates';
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
  const { plannerDaysAhead } = useCapabilities();
  const add = useAddMyMealPlanEntry();
  const pickables = usePickables({ menus: true });
  const [picked, setPicked] = useState<PickItem | null>(null);
  const [date, setDate] = useState(startDate);
  const [slot, setSlot] = useState<MealSlot>(startSlot);
  const [servings, setServings] = useState<number | null>(null);
  const [submitted, setSubmitted] = useState(false);
  const maxDate = plannerDaysAhead === null ? undefined : addDays(todayIso(), plannerDaysAhead);
  const chosen = target ?? picked;

  const dateError = submitted && date === '' ? t('kitchen.planner.dateRequired') : undefined;
  const pickError = submitted && chosen === null ? t('kitchen.planner.pickRequired') : undefined;

  const onSubmit = (event: SyntheticEvent) => {
    event.preventDefault();
    setSubmitted(true);
    if (chosen === null || date === '') return;
    add.mutate(
      { data: { date, slot, target: { kind: chosen.kind, id: chosen.id }, servings } },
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
        onError: failed,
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
          {...(maxDate ? { max: maxDate } : {})}
          data-cy="kitchen-planner-add-date"
        />
        {dateError ? <p className={styles.error}>{dateError}</p> : null}
        <Select
          label={t('kitchen.planner.slot')}
          value={slot}
          options={MEAL_SLOTS.map((value) => ({ value, label: t(`kitchen.slot.${value}`) }))}
          onChange={(event) => {
            const next = MEAL_SLOTS.find((value) => value === event.target.value);
            if (next !== undefined) setSlot(next);
          }}
          data-cy="kitchen-planner-add-slot"
        />
        <ServingsField value={servings} onChange={setServings} data-cy="kitchen-planner-add-servings" />
        <div className={styles.formActions}>
          <Button variant="ghost" size="lg" onClick={onClose} data-cy="kitchen-planner-add-cancel">
            {t('common.cancel')}
          </Button>
          <Button type="submit" variant="primary" size="lg" loading={add.isPending} data-cy="kitchen-planner-add-submit">
            {t('kitchen.planner.addSubmit')}
          </Button>
        </div>
      </form>
    </Modal>
  );
}
