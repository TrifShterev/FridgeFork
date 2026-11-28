import { useState } from 'react';

export type DayPart = 'morning' | 'afternoon' | 'evening';

function dayPart(hour: number): DayPart {
  if (hour < 12) return 'morning';
  return hour < 18 ? 'afternoon' : 'evening';
}

/** "Good evening": read once when the page opens (the clock is never read while rendering on the server). */
export function useDayPart(): DayPart {
  const [part] = useState<DayPart>(() => dayPart(new Date().getHours()));
  return part;
}
