import type { ParseKeys, TFunction } from 'i18next';
import type { LabelConfidence } from '../../api/generated/model/labelConfidence';
import type { LabelSource } from '../../api/generated/model/labelSource';

/** "Oven · rule · high": a stored dish type or yield group with where it came from. */
export function labelLine(t: TFunction, nameKey: ParseKeys, source: LabelSource | null, confidence: LabelConfidence | null): string {
  return [
    t(nameKey),
    source === null ? null : t(`admin.labelSource.${source}`),
    confidence === null ? null : t(`admin.labelConfidence.${confidence}`),
  ]
    .filter((part) => part !== null)
    .join(' \u00b7 ');
}
