import type { ImageSafety } from '@/api/nunam';

export const safetyLabels: Record<ImageSafety, string> = { safe: 'Safe', sensitive: 'Sensitive', explicit: 'Explicit' };
