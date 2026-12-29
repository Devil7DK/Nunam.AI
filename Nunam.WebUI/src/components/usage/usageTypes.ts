import type { FileType } from '@/api/nunam';

export const typeColor: Record<FileType, string> = {
  video: 'var(--usage-video)',
  image: 'var(--usage-image)',
  document: 'var(--usage-document)',
  audio: 'var(--usage-audio)',
  other: 'var(--usage-other)',
};

export const typeName: Record<FileType, string> = {
  video: 'Videos',
  image: 'Images',
  document: 'Documents',
  audio: 'Audio',
  other: 'Other files',
};

export function formatShare(share: number): string {
  if (share >= 0.995) return '100%';
  if (share < 0.001) return share > 0 ? '<0.1%' : '0%';
  return share < 0.1 ? `${(share * 100).toFixed(1)}%` : `${Math.round(share * 100)}%`;
}
