import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { NutritionUnitWeightDto } from '../../../api/generated/model/nutritionUnitWeightDto';
import type { Unit } from '../../../api/generated/model/unit';
import { useLanguage } from '../../../i18n/useLanguage';
import { Button } from '../../../ui/Button/Button';
import { Input } from '../../../ui/Input/Input';
import { Select } from '../../../ui/Select/Select';
import { Tag } from '../../../ui/Tag/Tag';
import { VisuallyHidden } from '../../../ui/VisuallyHidden/VisuallyHidden';
import { formatNumber, parseDecimal, UNIT_WEIGHT_UNITS } from './nutritionHelpers';
import styles from './Nutrition.module.css';

interface UnitWeightsProps {
  weights: NutritionUnitWeightDto[];
  busy: boolean;
  /** `grams` null confirms the stored weight. Goes through the preview before it is saved. */
  onSave: (unit: Unit, grams: number | null) => void;
  onDelete: (unit: Unit) => void;
}

/** Unit weights of one product: confirm, edit, add, delete. Only volume and countable units are offered. */
export function NutritionUnitWeights({ weights, busy, onSave, onDelete }: UnitWeightsProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const [editing, setEditing] = useState<Unit | null>(null);
  const [editText, setEditText] = useState('');
  const [newUnit, setNewUnit] = useState<Unit | ''>('');
  const [newText, setNewText] = useState('');

  const free = UNIT_WEIGHT_UNITS.filter((unit) => !weights.some((weight) => weight.unit === unit));
  const editValue = parseDecimal(editText);
  const newValue = parseDecimal(newText);

  return (
    <section className={styles.section} aria-labelledby="nutrition-unit-weights-title" data-cy="nutrition-unit-weights">
      <h3 id="nutrition-unit-weights-title">{t('admin.nutrition.weights.title')}</h3>
      {weights.length === 0 ? (
        <p className={styles.meta} data-cy="nutrition-unit-weights-empty">
          {t('admin.nutrition.weights.empty')}
        </p>
      ) : (
        <div className={styles.scroll}>
          <table className={styles.table} data-cy="nutrition-unit-weights-table">
            <thead>
              <tr>
                <th scope="col">{t('admin.nutrition.weights.unit')}</th>
                <th scope="col" className={styles.num}>
                  {t('admin.nutrition.weights.grams')}
                </th>
                <th scope="col">{t('admin.nutrition.weights.source')}</th>
                <th scope="col">
                  <VisuallyHidden>{t('admin.nutrition.weights.actions')}</VisuallyHidden>
                </th>
              </tr>
            </thead>
            <tbody>
              {weights.map((weight) => (
                <tr key={weight.unit} data-cy={`nutrition-unit-weight-${weight.unit}`}>
                  <th scope="row">{t(`unit.${weight.unit}`)}</th>
                  <td className={styles.num}>
                    {editing === weight.unit ? (
                      <Input
                        label={t('admin.nutrition.weights.gramsPer', { unit: t(`unit.${weight.unit}`) })}
                        inputMode="decimal"
                        value={editText}
                        onChange={(event) => {
                          setEditText(event.target.value);
                        }}
                        data-cy="nutrition-unit-weight-input"
                      />
                    ) : (
                      formatNumber(lang, weight.gramsPerUnit)
                    )}
                  </td>
                  <td>
                    <Tag tone={weight.status === 'confirmed' ? 'success' : 'notice'} data-cy="nutrition-unit-weight-status">
                      {t(`admin.nutrition.weights.status.${weight.status}`)}
                    </Tag>{' '}
                    <span className={styles.meta}>{t(`admin.nutrition.weights.sourceName.${weight.source}`)}</span>
                    {weight.portionDescription ? <p className={styles.meta}>{weight.portionDescription}</p> : null}
                  </td>
                  <td>
                    <div className={styles.actions}>
                      {editing === weight.unit ? (
                        <>
                          <Button
                            size="sm"
                            disabled={busy || editValue === null || editValue <= 0}
                            onClick={() => {
                              if (editValue !== null) onSave(weight.unit, editValue);
                              setEditing(null);
                            }}
                            data-cy="nutrition-unit-weight-save"
                          >
                            {t('admin.nutrition.weights.review')}
                          </Button>
                          <Button
                            size="sm"
                            variant="ghost"
                            onClick={() => {
                              setEditing(null);
                            }}
                            data-cy="nutrition-unit-weight-cancel"
                          >
                            {t('common.cancel')}
                          </Button>
                        </>
                      ) : (
                        <>
                          {weight.status === 'suggested' ? (
                            <Button
                              size="sm"
                              variant="secondary"
                              disabled={busy}
                              onClick={() => {
                                onSave(weight.unit, null);
                              }}
                              data-cy="nutrition-unit-weight-confirm"
                            >
                              {t('admin.nutrition.weights.confirm')}
                            </Button>
                          ) : null}
                          <Button
                            size="sm"
                            variant="outline"
                            disabled={busy}
                            onClick={() => {
                              setEditing(weight.unit);
                              setEditText(String(weight.gramsPerUnit).replace('.', lang === 'en' ? '.' : ','));
                            }}
                            data-cy="nutrition-unit-weight-edit"
                          >
                            {t('admin.nutrition.weights.edit')}
                          </Button>
                          <Button
                            size="sm"
                            variant="danger"
                            disabled={busy}
                            onClick={() => {
                              onDelete(weight.unit);
                            }}
                            data-cy="nutrition-unit-weight-delete"
                          >
                            {t('admin.nutrition.weights.delete')}
                          </Button>
                        </>
                      )}
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {free.length === 0 ? null : (
        <div className={styles.inlineForm} data-cy="nutrition-unit-weight-add">
          <Select
            label={t('admin.nutrition.weights.addUnit')}
            value={newUnit}
            options={[{ value: '', label: t('admin.nutrition.weights.chooseUnit') }, ...free.map((unit) => ({ value: unit, label: t(`unit.${unit}`) }))]}
            onChange={(event) => {
              setNewUnit(free.find((unit) => unit === event.target.value) ?? '');
            }}
            data-cy="nutrition-unit-weight-add-unit"
          />
          <Input
            label={t('admin.nutrition.weights.grams')}
            inputMode="decimal"
            value={newText}
            onChange={(event) => {
              setNewText(event.target.value);
            }}
            data-cy="nutrition-unit-weight-add-grams"
          />
          <Button
            variant="secondary"
            disabled={busy || newUnit === '' || newValue === null || newValue <= 0}
            onClick={() => {
              if (newUnit !== '' && newValue !== null) {
                onSave(newUnit, newValue);
                setNewUnit('');
                setNewText('');
              }
            }}
            data-cy="nutrition-unit-weight-add-submit"
          >
            {t('admin.nutrition.weights.add')}
          </Button>
        </div>
      )}
    </section>
  );
}
