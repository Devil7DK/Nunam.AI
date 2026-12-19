import { useState } from 'react';
import { EyeOff } from 'lucide-react';
import { useExplicitImages } from '@/lib/explicitImages';
import { cn } from '@/lib/utils';

/**
 * Blurs an explicit image until it is clicked, unless explicit images are set to show. Pass revealed and
 * onReveal to reveal several images with one click.
 */
export function Blurred({ explicit, children, label = 'See image', compact = false, revealed, onReveal, className }: {
  explicit: boolean;
  children: React.ReactNode;
  label?: string;
  compact?: boolean;
  revealed?: boolean;
  onReveal?: () => void;
  className?: string;
}) {
  const mode = useExplicitImages();
  const [own, setOwn] = useState(false);
  if (!explicit || mode === 'show' || (revealed ?? own)) return children;

  return (
    <div className={cn('relative overflow-hidden', className)}>
      <div aria-hidden className="pointer-events-none size-full scale-125 blur-3xl saturate-50 select-none">{children}</div>
      <button
        type="button"
        onClick={(e) => {
          e.stopPropagation();
          if (onReveal) onReveal();
          else setOwn(true);
        }}
        className="absolute inset-0 z-10 flex flex-col items-center justify-center gap-1 bg-black/40 text-xs text-white hover:bg-black/30"
        aria-label={`Explicit. ${label}`}
        title={`Explicit. ${label}`}
      >
        <EyeOff className="size-4" />
        {!compact && <span className="font-medium">{label}</span>}
      </button>
    </div>
  );
}
