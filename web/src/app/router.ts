import { createBrowserRouter } from 'react-router';
import { routes } from './routes';

/** The browser router. The route table lives in routes.ts so the prerender and the edge renderer can use it without a browser. */
export const router = createBrowserRouter(routes);
