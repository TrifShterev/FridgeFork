// Cloudflare Pages Function: forwards to the bundled handler (src/edge).
import edge from '../../../../functions-dist/edge.mjs';
import type { EdgeContext } from '../../../../src/edge/types';

export const onRequestGet = (context: EdgeContext): Promise<Response> => edge.cuisineHub(context);
export const onRequestHead = onRequestGet;
