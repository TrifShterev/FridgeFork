import type { ReactNode } from 'react';
import { Link, type LinkProps } from 'react-router';
import { buttonClasses, type ButtonLookProps } from './buttonClasses';

export interface ButtonLinkProps extends LinkProps, ButtonLookProps {
  iconStart?: ReactNode;
  iconEnd?: ReactNode;
  'data-cy'?: string;
}

/** A router link that looks like a Button (for navigation, not actions). */
export function ButtonLink({ variant, size, block, iconStart, iconEnd, className, children, ...rest }: ButtonLinkProps) {
  return (
    <Link {...rest} className={buttonClasses({ variant, size, block }, typeof className === 'string' ? className : undefined)}>
      {iconStart}
      {children}
      {iconEnd}
    </Link>
  );
}
