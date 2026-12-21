import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import './index.css';
import App from './App';

// last uncaught error, read by the --qa-live harness when a window renders blank
const w = window as unknown as { __lastError?: string };
window.addEventListener('error', (e) => { w.__lastError = String(e.message || e.error); });
window.addEventListener('unhandledrejection', (e) => { w.__lastError = String((e.reason as Error)?.message ?? e.reason); });

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
  </StrictMode>
);
