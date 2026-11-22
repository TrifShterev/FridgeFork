// Entry of the Cloudflare Pages Functions bundle (built by vite.functions.config.ts into functions-dist/edge.mjs).
// The thin files in web/functions/** only forward to these handlers.
import { handleCourseHub, handleCuisineHub } from './hubs';
import { handleAppRoute } from './appRoutes';
import { handleRecipe } from './recipe';
import { handleRoot } from './root';
import { handleSitemapFile, handleSitemapIndex } from './sitemaps';
import type { EdgeHandlers } from './types';

const handlers: EdgeHandlers = {
  root: handleRoot,
  recipe: handleRecipe,
  cuisineHub: handleCuisineHub,
  courseHub: handleCourseHub,
  sitemapIndex: handleSitemapIndex,
  sitemapFile: handleSitemapFile,
  appRoute: handleAppRoute,
};

export default handlers;
