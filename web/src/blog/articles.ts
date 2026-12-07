/** Article ids (the English slug) the screens link to. The links come from docs/blog-drafts/README.md sections 3 and 4. */
export const BLOG_ARTICLE = {
  whatToCook: 'what-to-cook-with-whats-in-your-fridge',
  stopWasting: 'how-to-stop-wasting-food',
  dateLabels: 'best-before-vs-use-by',
  organizeFridge: 'how-to-organize-your-fridge',
  useItUp: 'use-it-up-recipes',
  pantryStaples: 'pantry-staples-list',
  threeCourseMenus: 'three-course-menus-from-your-fridge',
  whatToEatTonight: 'what-should-i-eat-tonight',
  mealPlanning: 'meal-planning-for-beginners',
  budgetPlan: 'budget-meal-plan',
  organizeRecipes: 'organize-your-recipes',
  familyRecipes: 'digitize-family-recipes',
  dinnerRoulette: 'dinner-roulette-family-night',
  photoTest: 'ai-food-photo-test',
  photoTips: 'fridge-photo-tips',
  photoPrivacy: 'fridge-photo-privacy',
  restaurantKitchens: 'manage-restaurant-kitchens',
  businessFeatures: 'kitchen-features-for-food-businesses',
  marketsAndSuppliers: 'from-shopping-list-to-local-markets-and-suppliers',
  localMarkets: 'connect-local-food-markets-to-fridgefork',
  finnishClassics: 'finnish-classics-from-your-fridge',
  bulgarianClassics: 'bulgarian-classics-from-your-fridge',
} as const;

export type BlogArticleId = (typeof BLOG_ARTICLE)[keyof typeof BLOG_ARTICLE];

/** The articles that cards outside the blog show (the landing page's "From the blog" and the recipe hubs). */
export const BLOG_TEASER_IDS: readonly string[] = [
  BLOG_ARTICLE.whatToCook,
  BLOG_ARTICLE.stopWasting,
  BLOG_ARTICLE.dateLabels,
  BLOG_ARTICLE.mealPlanning,
  BLOG_ARTICLE.useItUp,
  BLOG_ARTICLE.finnishClassics,
  BLOG_ARTICLE.bulgarianClassics,
];
