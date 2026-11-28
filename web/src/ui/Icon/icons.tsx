// Decorative inline icons (paths from the design boards). They use currentColor and are aria-hidden;
// the control that holds an icon provides the accessible name.
import { useId, type ReactNode } from 'react';
import styles from './icons.module.css';

interface IconProps {
  size?: number;
  className?: string;
}

const common = {
  'aria-hidden': true,
  focusable: false,
} as const;

/**
 * The FridgeFork mark: a chef's hat over a berry tile with a white fork. Colours come from the tokens through the
 * module classes, so the mark always matches the theme. Height is the size prop; the width keeps the 44:48 proportion.
 */
export function ForkLogoIcon({ size = 36, className }: IconProps) {
  return (
    <svg {...common} width={(size * 44) / 48} height={size} viewBox="0 0 44 48" className={className}>
      <path d="M10 14a7 7 0 0 1 6-9 8 8 0 0 1 12 0 7 7 0 0 1 6 9z" className={styles.logoHat} strokeWidth="2" />
      <rect x="11" y="13" width="22" height="6" rx="2" className={styles.logoHat} strokeWidth="2" />
      <rect x="9" y="19" width="26" height="22" rx="8" className={styles.logoTile} />
      <path d="M17 24v6a5 5 0 0 0 10 0v-6M22 24v20" className={styles.logoFork} strokeWidth="2.4" fill="none" strokeLinecap="round" />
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

/* ---------- Kitchen line icons: 24px grid, 1.8 stroke, currentColor ---------- */

interface LineIconProps extends IconProps {
  /** Fills the shape with currentColor (the saved heart). */
  filled?: boolean;
}

function LineIcon({ size = 20, className, filled = false, children }: LineIconProps & { children: ReactNode }) {
  return (
    <svg
      {...common}
      width={size}
      height={size}
      viewBox="0 0 24 24"
      className={className}
      fill={filled ? 'currentColor' : 'none'}
      stroke="currentColor"
      strokeWidth="1.8"
      strokeLinecap="round"
      strokeLinejoin="round"
    >
      {children}
    </svg>
  );
}

/** A die: "Spin" and the suggestions. */
export function DiceIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <rect x="4" y="4" width="16" height="16" rx="4" />
      <circle cx="9" cy="9" r="1.2" fill="currentColor" stroke="none" />
      <circle cx="15" cy="15" r="1.2" fill="currentColor" stroke="none" />
      <circle cx="12" cy="12" r="1.2" fill="currentColor" stroke="none" />
    </LineIcon>
  );
}

/** A shopping cart: the shopping list. */
export function CartIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <path d="M3 4h2l2.4 11h10.2L20 7H6.2" />
      <circle cx="9" cy="19" r="1.4" />
      <circle cx="17" cy="19" r="1.4" />
    </LineIcon>
  );
}

/** A serving dome: menus. */
export function ClocheIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <path d="M4 17a8 8 0 0 1 16 0M3 17h18M12 7V5" />
    </LineIcon>
  );
}

/** A heart, filled when the item is saved. */
export function HeartIcon(props: LineIconProps) {
  return (
    <LineIcon {...props}>
      <path d="M12 20s-7.5-4.6-7.5-10.2A4.3 4.3 0 0 1 12 7.4a4.3 4.3 0 0 1 7.5 2.4C19.5 15.4 12 20 12 20z" />
    </LineIcon>
  );
}

/** A speech bubble: comments. */
export function CommentIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <path d="M5 5h14a1.5 1.5 0 0 1 1.5 1.5v8A1.5 1.5 0 0 1 19 16h-7l-4.5 4v-4H5a1.5 1.5 0 0 1-1.5-1.5v-8A1.5 1.5 0 0 1 5 5z" />
    </LineIcon>
  );
}

/** A bell: reminders and notices. */
export function BellIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <path d="M6 16V11a6 6 0 0 1 12 0v5l1.5 2h-15zM10 20.5a2 2 0 0 0 4 0" />
    </LineIcon>
  );
}

/** A shield: admin and security. */
export function ShieldIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <path d="M12 3l7 2.5V11c0 4.5-3 8-7 10-4-2-7-5.5-7-10V5.5z" />
      <path d="M9 12l2.2 2.2L15.5 10" />
    </LineIcon>
  );
}

/** A chef's hat: the company area and the account avatar preset. */
export function ChefHatIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <path d="M7 14a4 4 0 0 1-.5-7.9 5 5 0 0 1 11 0A4 4 0 0 1 17 14z" />
      <path d="M7 14v6h10v-6M7 17.5h10" />
    </LineIcon>
  );
}

/** A grip of six dots: drag handle. */
export function DragIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <circle cx="9" cy="6" r="1.1" fill="currentColor" stroke="none" />
      <circle cx="15" cy="6" r="1.1" fill="currentColor" stroke="none" />
      <circle cx="9" cy="12" r="1.1" fill="currentColor" stroke="none" />
      <circle cx="15" cy="12" r="1.1" fill="currentColor" stroke="none" />
      <circle cx="9" cy="18" r="1.1" fill="currentColor" stroke="none" />
      <circle cx="15" cy="18" r="1.1" fill="currentColor" stroke="none" />
    </LineIcon>
  );
}

/** A clock: cooking time. */
export function ClockIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <circle cx="12" cy="12" r="8.5" />
      <path d="M12 7.5V12l3 2" />
    </LineIcon>
  );
}

/** A pen: my recipes and edit. */
export function PenIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <path d="M14 4l6 6-10 10H4v-6z" />
      <path d="M12 6l6 6" />
    </LineIcon>
  );
}

/** A circle with an exclamation mark: an error that is not shown by colour alone. */
export function AlertCircleIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <circle cx="12" cy="12" r="9" />
      <path d="M12 7.5v5.5" />
      <circle cx="12" cy="16.5" r="0.9" fill="currentColor" stroke="none" />
    </LineIcon>
  );
}

/** Category icons (CategoryTile). */
export function DairyIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <path d="M8 3h8l1 4v13a1 1 0 0 1-1 1H8a1 1 0 0 1-1-1V7z" />
      <path d="M7 7h10M10 13h4" />
    </LineIcon>
  );
}

export function VegetablesIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <path d="M12 21v-8" />
      <path d="M12 13c0-4 3-6 7-6 0 4-3 6-7 6z" />
      <path d="M12 16c0-3-2-5-6-5 0 3 2 5 6 5z" />
    </LineIcon>
  );
}

export function MeatIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <path d="M3 12c3-5 8-6 12-3l5-2v10l-5-2c-4 3-9 2-12-3z" />
      <circle cx="16.5" cy="11" r="0.8" fill="currentColor" stroke="none" />
    </LineIcon>
  );
}

export function PantryIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <path d="M8 3h8" />
      <path d="M7 6h10a1 1 0 0 1 1 1v12a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2V7a1 1 0 0 1 1-1z" />
      <path d="M6 11h12" />
    </LineIcon>
  );
}

export function BasketIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <path d="M4 9h16l-1.5 10a1 1 0 0 1-1 .9h-11a1 1 0 0 1-1-.9z" />
      <path d="M8 9l3-5M16 9l-3-5" />
    </LineIcon>
  );
}

/** Sliders: the filters button. */
export function FilterIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <path d="M4 7h10M18 7h2M4 17h2M10 17h10" />
      <circle cx="16" cy="7" r="2" />
      <circle cx="8" cy="17" r="2" />
    </LineIcon>
  );
}

/** A leaf: vegetarian. */
export function DietLeafIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <path d="M5 19c8 0 14-6 14-14-8 0-14 6-14 14z" />
      <path d="M5 19l7-7" />
    </LineIcon>
  );
}

/** A sprout: vegan. */
export function SproutIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <path d="M12 20v-8" />
      <path d="M12 12c0-4 2.5-6 7-6 0 4-2.5 6-7 6z" />
      <path d="M12 15c0-3-2-5-6-5 0 3 2 5 6 5z" />
    </LineIcon>
  );
}

/** An ear of wheat: gluten free. */
export function WheatIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <path d="M12 21V8" />
      <path d="M12 8c-2.5 0-3.5-1.5-3.5-3.5 2.5 0 3.5 1.5 3.5 3.5zM12 8c2.5 0 3.5-1.5 3.5-3.5-2.5 0-3.5 1.5-3.5 3.5z" />
      <path d="M12 13c-2.5 0-3.5-1.5-3.5-3.5 2.5 0 3.5 1.5 3.5 3.5zM12 13c2.5 0 3.5-1.5 3.5-3.5-2.5 0-3.5 1.5-3.5 3.5z" />
      <path d="M12 18c-2.5 0-3.5-1.5-3.5-3.5 2.5 0 3.5 1.5 3.5 3.5zM12 18c2.5 0 3.5-1.5 3.5-3.5-2.5 0-3.5 1.5-3.5 3.5z" />
    </LineIcon>
  );
}

/** A milk drop: lactose free. */
export function DropIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <path d="M12 3.5c3.5 4 6 7 6 10a6 6 0 0 1-12 0c0-3 2.5-6 6-10z" />
    </LineIcon>
  );
}

/** A flame: keto. */
export function FlameIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <path d="M12 3c1 4 5 5.5 5 10.5a5 5 0 0 1-10 0c0-2 1-3.5 2-4.5 0 2 1 2.5 1.5 2.5C10 8 11 5.5 12 3z" />
    </LineIcon>
  );
}

/** A sun: Mediterranean. */
export function SunIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <circle cx="12" cy="12" r="4" />
      <path d="M12 3v2M12 19v2M3 12h2M19 12h2M5.6 5.6L7 7M17 17l1.4 1.4M5.6 18.4L7 17M17 7l1.4-1.4" />
    </LineIcon>
  );
}

/** A fish: pescatarian. */
export function FishIcon(props: IconProps) {
  return (
    <LineIcon {...props}>
      <path d="M3 12c3-5 9-6 13-3l4-3v12l-4-3c-4 3-10 2-13-3z" />
      <circle cx="8.5" cy="11" r="0.9" fill="currentColor" stroke="none" />
    </LineIcon>
  );
}
