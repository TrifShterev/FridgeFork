import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '../../ui/Button/Button';
import { Input, type InputProps } from '../../ui/Input/Input';

export interface PasswordInputProps extends Omit<InputProps, 'type' | 'labelAside'> {
  /** Controlled visibility, to show or hide several fields together (new password and its confirmation). */
  visible?: boolean;
  onVisibleChange?: (visible: boolean) => void;
  /** Selector of the Show/Hide button (default `${data-cy}-toggle`). */
  toggleDataCy?: string;
  /** Extra content beside the toggle on the label row, e.g. "Forgot password?". */
  aside?: InputProps['labelAside'];
}

/** A password field with a Show/Hide toggle. Every password field in the app uses it. */
export function PasswordInput({ visible, onVisibleChange, toggleDataCy, aside, 'data-cy': dataCy, ...rest }: PasswordInputProps) {
  const { t } = useTranslation();
  const [ownVisible, setOwnVisible] = useState(false);
  const shown = visible ?? ownVisible;
  const toggle = () => {
    if (onVisibleChange) onVisibleChange(!shown);
    else setOwnVisible(!shown);
  };
  const toggleCy = toggleDataCy ?? (dataCy ? `${dataCy}-toggle` : undefined);

  return (
    <Input
      {...rest}
      type={shown ? 'text' : 'password'}
      autoCapitalize="off"
      spellCheck={false}
      labelAside={
        <>
          {aside}
          <Button variant="link" size="sm" onClick={toggle} aria-pressed={shown} data-cy={toggleCy}>
            {shown ? t('auth.reset.hide') : t('auth.reset.show')}
          </Button>
        </>
      }
      data-cy={dataCy}
    />
  );
}
