import type { SectionId } from '../types';
import { PerformanceSection } from './PerformanceSection';
import { ControllerSection } from './ControllerSection';
import { CaptureSection } from './CaptureSection';
import { StatsSection } from './StatsSection';
import { ToolsSection } from './ToolsSection';
import { SettingsSection } from './SettingsSection';

export default function Bodies({ id }: { id: SectionId }) {
  switch (id) {
    case 'performance': return <PerformanceSection />;
    case 'controller': return <ControllerSection />;
    case 'capture': return <CaptureSection />;
    case 'stats': return <StatsSection />;
    case 'tools': return <ToolsSection />;
    case 'settings': return <SettingsSection />;
  }
}
