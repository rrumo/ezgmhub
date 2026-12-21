import { useEffect, useRef } from 'react';
import { focusEl, padMode } from '../nav';

/**
 * Restores gamepad focus to the opener control when a modal dialog or sheet closes.
 */
export function useRestoreFocus() {
  const open = useRef(false);
  useEffect(() => {
    open.current = true;
    const a = document.activeElement;
    const opener = a instanceof HTMLElement && a !== document.body ? a : null;
    return () => {
      open.current = false;
      window.setTimeout(() => {
        if (!open.current && padMode && opener?.isConnected && opener.getBoundingClientRect().width > 0) focusEl(opener);
      }, 30);
    };
  }, []);
}
