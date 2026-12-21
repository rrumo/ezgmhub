import { Cpu, Gamepad2, Camera, Wrench, Settings2, BarChart3, type LucideIcon } from 'lucide-react';
import type { I18nKey } from '../i18n';
import type { SectionId } from '../types';

export interface SectionMeta {
  id: SectionId;
  labelKey: I18nKey;
  hintKey: I18nKey;
  icon: LucideIcon;
}

export const SECTIONS: SectionMeta[] = [
  { id: 'performance', labelKey: 'sec.performance.label', hintKey: 'sec.performance.hint', icon: Cpu },
  { id: 'controller', labelKey: 'sec.controller.label', hintKey: 'sec.controller.hint', icon: Gamepad2 },
  { id: 'capture', labelKey: 'sec.capture.label', hintKey: 'sec.capture.hint', icon: Camera },
  { id: 'stats', labelKey: 'sec.stats.label', hintKey: 'sec.stats.hint', icon: BarChart3 },
  { id: 'tools', labelKey: 'sec.tools.label', hintKey: 'sec.tools.hint', icon: Wrench },
  { id: 'settings', labelKey: 'sec.settings.label', hintKey: 'sec.settings.hint', icon: Settings2 },
];

export const sectionMeta = (id: SectionId) => SECTIONS.find((s) => s.id === id)!;
