import { useEffect, useState } from 'react';

const step = 60_000;

/** The current time for ages like `5m ago`; it moves on every minute and when the window is shown again. */
export function useNow(): Date {
  const [now, setNow] = useState(() => new Date());
  useEffect(() => {
    const update = () => {
      if (document.visibilityState === 'visible') {
        setNow(new Date());
      }
    };
    const timer = setInterval(update, step);
    document.addEventListener('visibilitychange', update);
    return () => {
      clearInterval(timer);
      document.removeEventListener('visibilitychange', update);
    };
  }, []);
  return now;
}
