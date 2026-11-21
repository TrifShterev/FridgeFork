// Decorative inline icons (paths from the design boards). They use currentColor and are aria-hidden;
// the control that holds an icon provides the accessible name.
import { useId } from 'react';
import styles from './icons.module.css';

interface IconProps {
  size?: number;
  className?: string;
}

const common = {
  'aria-hidden': true,
  focusable: false,
} as const;

export function ForkLogoIcon({ size = 36, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 34 34" className={className}>
      <rect width="34" height="34" rx="11" className={styles.logoTile} />
      <path
        d="M12 8v7a5 5 0 0 0 10 0V8M17 8v18"
        className={styles.logoFork}
        strokeWidth="2.4"
        fill="none"
        strokeLinecap="round"
      />
    </svg>
  );
}

export function CloseIcon({ size = 16, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 16 16" className={className}>
      <path d="M4 4l8 8M12 4l-8 8" stroke="currentColor" strokeWidth="2" strokeLinecap="round" />
    </svg>
  );
}

export function ChevronLeftIcon({ size = 16, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 16 16" className={className}>
      <path d="M10 3L5 8l5 5" stroke="currentColor" strokeWidth="2" fill="none" strokeLinecap="round" strokeLinejoin="round" />
    </svg>
  );
}

export function ChevronDownIcon({ size = 16, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 16 16" className={className}>
      <path d="M3 6l5 5 5-5" stroke="currentColor" strokeWidth="2" fill="none" strokeLinecap="round" strokeLinejoin="round" />
    </svg>
  );
}

export function ArrowRightIcon({ size = 18, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 18 18" className={className}>
      <path d="M4 9h10M10 5l4 4-4 4" stroke="currentColor" strokeWidth="2.2" fill="none" strokeLinecap="round" strokeLinejoin="round" />
    </svg>
  );
}

export function BookmarkIcon({ size = 16, className, filled = false }: IconProps & { filled?: boolean }) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 16 16" className={className}>
      <path
        d="M4 2h8v12l-4-3-4 3z"
        stroke="currentColor"
        strokeWidth="1.6"
        fill={filled ? 'currentColor' : 'none'}
        strokeLinejoin="round"
      />
    </svg>
  );
}

const FORK_PATH =
  'M5.5 3.5a1 1 0 0 1 2 0V8H11V3.5a1 1 0 0 1 2 0V8h3.5V3.5a1 1 0 0 1 2 0V10c0 3-2 4.8-4.5 5.2V21a1.5 1.5 0 0 1-3 0v-5.8C7.5 14.8 5.5 13 5.5 10z';

/**
 * The Fork-o-meter fork: an outline with a currentColor fill covering `fill` (0 to 1) of its width, so a rating of
 * 4.3 can show a fork filled to 30%. Hand-drawn; used in the rating row and the small card badge.
 */
export function ForkRatingIcon({ size = 20, className, fill = 0 }: IconProps & { fill?: number }) {
  const clipId = useId();
  const share = Math.min(1, Math.max(0, fill));
  const partial = share > 0 && share < 1;
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 24 24" className={className}>
      {partial ? (
        <clipPath id={clipId}>
          <rect x="0" y="0" width={24 * share} height="24" />
        </clipPath>
      ) : null}
      <path d={FORK_PATH} fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinejoin="round" />
      {share > 0 ? (
        <path
          d={FORK_PATH}
          fill="currentColor"
          stroke="currentColor"
          strokeWidth="1.5"
          strokeLinejoin="round"
          {...(partial ? { clipPath: `url(#${clipId})` } : {})}
        />
      ) : null}
    </svg>
  );
}

export function LockIcon({ size = 18, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 18 18" className={className}>
      <rect x="3.5" y="8" width="11" height="8" rx="2" stroke="currentColor" strokeWidth="1.6" fill="none" />
      <path d="M6 8V6a3 3 0 0 1 6 0v2" stroke="currentColor" strokeWidth="1.6" fill="none" />
    </svg>
  );
}

export function CheckCircleIcon({ size = 24, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 22 22" className={className}>
      <circle cx="11" cy="11" r="10" fill="currentColor" />
      <path
        d="M6.5 11.5l3 3 6-6.5"
        className={styles.checkMark}
        strokeWidth="2.2"
        fill="none"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
    </svg>
  );
}

export function MinusIcon({ size = 16, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 16 16" className={className}>
      <path d="M3 8h10" stroke="currentColor" strokeWidth="2" strokeLinecap="round" />
    </svg>
  );
}

export function PlusIcon({ size = 16, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 16 16" className={className}>
      <path d="M8 3v10M3 8h10" stroke="currentColor" strokeWidth="2" strokeLinecap="round" />
    </svg>
  );
}

export function TrashIcon({ size = 16, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 16 16" className={className}>
      <path
        d="M3 4h10M6.5 4V2.5h3V4M4.5 4l.7 9.5h5.6l.7-9.5"
        stroke="currentColor"
        strokeWidth="1.5"
        fill="none"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
    </svg>
  );
}

export function HomeIcon({ size = 22, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 22 22" className={className}>
      <path d="M3 10l8-7 8 7v9H3z" stroke="currentColor" strokeWidth="1.8" fill="none" strokeLinejoin="round" />
    </svg>
  );
}

export function FridgeIcon({ size = 22, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 22 22" className={className}>
      <rect x="5" y="2" width="12" height="18" rx="2.5" stroke="currentColor" strokeWidth="1.8" fill="none" />
      <path d="M5 9h12M8 5v2M8 12v3" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" />
    </svg>
  );
}

export function ForkIcon({ size = 22, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 22 22" className={className}>
      <path d="M7 3v7a3 3 0 0 0 6 0V3M10 3v16" stroke="currentColor" strokeWidth="1.8" fill="none" strokeLinecap="round" />
    </svg>
  );
}

export function LeafIcon({ size = 22, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 22 22" className={className}>
      <path
        d="M4 18C4 9 9 4 18 4c0 9-5 14-12 14M4 18c2-4 5-7 9-9"
        stroke="currentColor"
        strokeWidth="1.8"
        fill="none"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
    </svg>
  );
}

export function ExternalLinkIcon({ size = 14, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 16 16" className={className}>
      <path
        d="M9 3h4v4M13 3L7.5 8.5M12 9.5V13H3V4h3.5"
        stroke="currentColor"
        strokeWidth="1.6"
        fill="none"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
    </svg>
  );
}

/** Two arrows chasing each other: "Spin the fork!". */
export function SpinIcon({ size = 16, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 16 16" className={className}>
      <path
        d="M13 6.5A5 5 0 0 0 4 5M3 2.5V5h2.5M3 9.5A5 5 0 0 0 12 11M13 13.5V11h-2.5"
        stroke="currentColor"
        strokeWidth="1.6"
        fill="none"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
    </svg>
  );
}

/** Search magnifier. */
export function SearchIcon({ size = 22, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 22 22" className={className}>
      <circle cx="9.5" cy="9.5" r="6" stroke="currentColor" strokeWidth="1.8" fill="none" />
      <path d="M14 14l5 5" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" />
    </svg>
  );
}

/** A plain tick, drawn inside the Checkbox box. */
export function CheckIcon({ size = 16, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 16 16" className={className}>
      <path d="M3.5 8.5l3 3 6-7" stroke="currentColor" strokeWidth="2.2" fill="none" strokeLinecap="round" strokeLinejoin="round" />
    </svg>
  );
}

/** A checklist: three ticked rows. The shopping list. */
export function ListIcon({ size = 18, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 18 18" className={className}>
      <path
        d="M2.5 4l1.3 1.3 2.4-2.6M2.5 9l1.3 1.3 2.4-2.6M2.5 14l1.3 1.3 2.4-2.6M9.5 4h6M9.5 9h6M9.5 14h6"
        stroke="currentColor"
        strokeWidth="1.6"
        fill="none"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
    </svg>
  );
}

/** Two overlapping sheets: copy to the clipboard. */
export function CopyIcon({ size = 16, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 16 16" className={className}>
      <rect x="5.5" y="5.5" width="8" height="8" rx="1.8" stroke="currentColor" strokeWidth="1.5" fill="none" />
      <path
        d="M10.5 5.5V4A1.5 1.5 0 0 0 9 2.5H4A1.5 1.5 0 0 0 2.5 4v5A1.5 1.5 0 0 0 4 10.5h1.5"
        stroke="currentColor"
        strokeWidth="1.5"
        fill="none"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
    </svg>
  );
}

/** A printer. */
export function PrintIcon({ size = 16, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 16 16" className={className}>
      <path
        d="M4.5 6V2.5h7V6M4.5 9.5h7v4h-7z"
        stroke="currentColor"
        strokeWidth="1.5"
        fill="none"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
      <rect x="2" y="6" width="12" height="5.5" rx="1.5" stroke="currentColor" strokeWidth="1.5" fill="none" />
    </svg>
  );
}

/** A camera. */
export function CameraIcon({ size = 22, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 24 24" className={className}>
      <path
        d="M4 8.5A1.5 1.5 0 0 1 5.5 7h2.2l1.1-1.8A1 1 0 0 1 9.7 4.7h4.6a1 1 0 0 1 .9.5L16.3 7h2.2A1.5 1.5 0 0 1 20 8.5v9a1.5 1.5 0 0 1-1.5 1.5h-13A1.5 1.5 0 0 1 4 17.5z"
        stroke="currentColor"
        strokeWidth="1.6"
        fill="none"
        strokeLinejoin="round"
      />
      <circle cx="12" cy="12.8" r="3.2" stroke="currentColor" strokeWidth="1.6" fill="none" />
    </svg>
  );
}

export function CalendarIcon({ size = 18, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 16 16" className={className}>
      <path
        d="M3 4.5h10v8.5H3zM3 7h10M5.5 2.5v3M10.5 2.5v3"
        stroke="currentColor"
        strokeWidth="1.5"
        fill="none"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
    </svg>
  );
}

export function BookIcon({ size = 18, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 16 16" className={className}>
      <path
        d="M3.5 2.5h8a1 1 0 0 1 1 1v9.5h-8a1 1 0 0 1-1-1zM3.5 11.5a1 1 0 0 1 1-1h8"
        stroke="currentColor"
        strokeWidth="1.5"
        fill="none"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
    </svg>
  );
}

export function ArrowUpIcon({ size = 16, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 16 16" className={className}>
      <path d="M8 13V3M4 7l4-4 4 4" stroke="currentColor" strokeWidth="1.5" fill="none" strokeLinecap="round" strokeLinejoin="round" />
    </svg>
  );
}

export function ArrowDownIcon({ size = 16, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 16 16" className={className}>
      <path d="M8 3v10M4 9l4 4 4-4" stroke="currentColor" strokeWidth="1.5" fill="none" strokeLinecap="round" strokeLinejoin="round" />
    </svg>
  );
}

export function MoreIcon({ size = 22, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 24 24" className={className}>
      <circle cx="5" cy="12" r="2" fill="currentColor" />
      <circle cx="12" cy="12" r="2" fill="currentColor" />
      <circle cx="19" cy="12" r="2" fill="currentColor" />
    </svg>
  );
}

export function PencilIcon({ size = 16, className }: IconProps) {
  return (
    <svg {...common} width={size} height={size} viewBox="0 0 16 16" className={className}>
      <path
        d="M10.5 3l2.5 2.5L5.5 13H3v-2.5L10.5 3z"
        stroke="currentColor"
        strokeWidth="1.5"
        fill="none"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
    </svg>
  );
}
