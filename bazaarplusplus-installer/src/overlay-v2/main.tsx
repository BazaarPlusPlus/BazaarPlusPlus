import { createRoot } from 'react-dom/client';
import { OverlayV2App } from './OverlayV2App';
import { readOptions } from './options';
import './overlay-v2.css';

const options = readOptions(window.location.search);
document.documentElement.lang = options.lang === 'zh' ? 'zh-CN' : 'en';
createRoot(document.getElementById('root')!).render(
  <OverlayV2App options={options} />
);
