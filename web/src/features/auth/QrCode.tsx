import { useEffect, useState } from 'react';
import styles from './Auth.module.css';

const QUIET_ZONE = 4;

interface QrShape {
  size: number;
  path: string;
}

export interface QrCodeProps {
  /** The text to encode (an otpauth:// URI). */
  value: string;
  /** Accessible name; the secret itself is never put in it. */
  label: string;
  'data-cy'?: string;
}

/**
 * QR code drawn as one SVG path (no innerHTML). The encoder is loaded on demand,
 * so the login page does not pay for it until an admin enrols an authenticator.
 */
export function QrCode({ value, label, 'data-cy': dataCy }: QrCodeProps) {
  const [shape, setShape] = useState<QrShape | null>(null);

  useEffect(() => {
    let cancelled = false;
    void import('qrcode').then(({ create }) => {
      if (cancelled) return;
      const { size, data } = create(value, { errorCorrectionLevel: 'M' }).modules;
      let path = '';
      for (let row = 0; row < size; row++) {
        for (let col = 0; col < size; col++) {
          if (data[row * size + col]) path += `M${col + QUIET_ZONE} ${row + QUIET_ZONE}h1v1h-1z`;
        }
      }
      setShape({ size: size + QUIET_ZONE * 2, path });
    });
    return () => {
      cancelled = true;
    };
  }, [value]);

  if (!shape) return <div className={styles.qrPlaceholder} aria-hidden="true" />;
  return (
    <svg
      className={styles.qr}
      viewBox={`0 0 ${shape.size} ${shape.size}`}
      role="img"
      aria-label={label}
      shapeRendering="crispEdges"
      data-cy={dataCy}
    >
      <rect width={shape.size} height={shape.size} className={styles.qrBackground} />
      <path d={shape.path} className={styles.qrModules} />
    </svg>
  );
}
