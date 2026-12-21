import { useEffect, useRef } from 'react';
import { observeEffect } from '../enchantment-fx/renderer';
import type { CardSize } from '../types';
import { socketPass, type SocketFxSource } from './program';

export function SocketFace({
  source,
  size,
  still,
  fixedTime
}: {
  source: SocketFxSource;
  size: CardSize;
  still: boolean;
  fixedTime?: number;
}) {
  const canvas = useRef<HTMLCanvasElement>(null);
  useEffect(() => {
    if (canvas.current)
      return observeEffect(
        canvas.current,
        {
          source,
          transparent: true,
          prepare: async () => socketPass(await source.material(), size)
        },
        still,
        fixedTime
      );
  }, [source, size, still, fixedTime]);
  return (
    <canvas
      ref={canvas}
      width={0}
      height={0}
      aria-hidden="true"
      className="bpp-card-socket-fx"
    />
  );
}
