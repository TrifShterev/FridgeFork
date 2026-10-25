import type { ButtonHTMLAttributes, ReactNode } from 'react';
import { buttonClasses, spinnerClass, type ButtonLookProps } from './buttonClasses';

export interface ButtonProps extends ButtonHTMLAttributes<HTMLButtonElement>, ButtonLookProps {
  /** Icon rendered before the label (decorative). */
  iconStart?: ReactNode;
  /** Icon rendered after the label (decorative). */
  iconEnd?: ReactNode;
  /** Shows a spinner, sets aria-busy and disables the button. */
  loading?: boolean;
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
  className,
  type = 'button',
  children,
  ...rest
}: ButtonProps) {
  return (
    <button
      {...rest}
      // eslint-disable-next-line react/button-has-type -- type is constrained by ButtonHTMLAttributes and defaults to "button"
      type={type}
      className={buttonClasses({ variant, size, block }, className)}
      disabled={disabled === true || loading}
      aria-busy={loading || undefined}
    >
      {loading ? <span className={spinnerClass} aria-hidden="true" /> : iconStart}
      {children}
      {iconEnd}
    </button>
  );
}
