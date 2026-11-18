import { useTranslation } from 'react-i18next';
import { CameraIcon } from '../../ui/Icon/icons';
import { LockedFeature } from '../../ui/LockedFeature/LockedFeature';

export interface SnapBetaProps {
  /** `page` for the history page, `card` for the fridge page. */
  size?: 'page' | 'card';
}

/** SnapMyFridge is in a closed beta for the person's plan: no upsell, only a note that it opens soon. */
export function SnapBeta({ size = 'card' }: SnapBetaProps) {
  const { t } = useTranslation();
  return (
    <LockedFeature
      size={size}
      headingLevel={size === 'page' ? 'h1' : 'h2'}
      icon={<CameraIcon size={26} />}
      title={t('snap.beta.title')}
      body={t('snap.beta.body')}
      data-cy="snap-beta"
    />
  );
}
