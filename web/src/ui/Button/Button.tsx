import type { ButtonHTMLAttributes, ReactNode, Ref } from 'react';
import { buttonClasses, spinnerClass, type ButtonLookProps } from './buttonClasses';

export interface ButtonProps extends ButtonHTMLAttributes<HTMLButtonElement>, ButtonLookProps {
  /** Icon rendered before the label (decorative). */
  iconStart?: ReactNode;
  /** Icon rendered after the label (decorative). */
  iconEnd?: ReactNode;
  /** Shows a spinner and sets aria-busy. The button stays focusable (aria-disabled) and ignores clicks while loading or when `aria-disabled` is set. */
  loading?: boolean;
  ref?: Ref<HTMLButtonElement>;
  'data-cy'?: string;
}

/** Design-system button. Defaults to type="button" so it never submits a form by accident. */
export function Button({
  variant,
  size,
  block,
  iconStart,
  iconEnd,
  loading = false,
  disabled,
  onClick,
  className,
  type = 'button',
  'aria-disabled': ariaDisabled,
  'aria-busy': ariaBusy,
  children,
  ...rest
}: ButtonProps) {
  return (
    <button
      {...rest}
      // eslint-disable-next-line react/button-has-type -- type is constrained by ButtonHTMLAttributes and defaults to "button"
      type={type}
      className={buttonClasses({ variant, size, block }, className)}
      disabled={disabled === true}
      aria-disabled={loading || ariaDisabled === true || ariaDisabled === 'true' || undefined}
      aria-busy={loading || ariaBusy === true || ariaBusy === 'true' || undefined}
      onClick={
        loading || ariaDisabled === true || ariaDisabled === 'true'
          ? (event) => {
              event.preventDefault(); // also stops a submit button from sending its form
            }
          : onClick
      }
    >
      {loading ? <span className={spinnerClass} aria-hidden="true" /> : iconStart}
      {children}
      {iconEnd}
    </button>
  );
}
