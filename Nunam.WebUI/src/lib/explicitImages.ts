import { createContext, useContext } from 'react';

/**
 * How images rated explicit are shown: left out of results, blurred until clicked, or shown as they are.
 * Kept only in memory, so every visit starts at hide.
 */
export type ExplicitImages = 'hide' | 'blur' | 'show';

export const ExplicitImagesContext = createContext<ExplicitImages>('hide');

export const useExplicitImages = () => useContext(ExplicitImagesContext);
