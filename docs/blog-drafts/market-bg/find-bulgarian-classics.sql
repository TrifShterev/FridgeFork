-- Read-only. Finds Bulgarian classics in the FridgeFork catalogue for the BG-only blog article.
-- Run:  sqlcmd -S . -d FridgeFork -E -f i:65001,o:65001 -W -s "|" -i find-bulgarian-classics.sql -o find-bulgarian-classics.out.txt
SET NOCOUNT ON;
DECLARE @dish TABLE (Dish nvarchar(40), Pattern nvarchar(60));
INSERT @dish VALUES
 (N'shopska',  N'%шопска салата%'), (N'tarator', N'%таратор%'), (N'mishmash', N'%миш%маш%'),
 (N'peppers',  N'%пълнени чушки%'), (N'musaka',  N'%мусака%'),  (N'banitsa',  N'%баница%'),
 (N'sarmi',    N'%сарми%'),         (N'kavarma', N'%кавърма%'), (N'bob',      N'%боб чорба%'),
 (N'gyuvech',  N'%гювеч%'),         (N'snezhanka', N'%снежанка%'), (N'leshta', N'%леща%');

WITH t AS (
  SELECT r.Id, r.Slug, r.Origin, r.Visibility, r.Cuisine, r.Course, r.Minutes, r.ExternalId,
         CASE WHEN r.ImageKey IS NULL THEN 0 ELSE 1 END AS HasPhoto,
         bg.Title AS TitleBg, en.Title AS TitleEn, bg.Status AS StBg, en.Status AS StEn, fi.Status AS StFi,
         (SELECT COUNT(*) FROM RecipeIngredients i WHERE i.RecipeId = r.Id) AS Ingredients
  FROM Recipes r
  JOIN RecipeTranslations bg ON bg.RecipeId = r.Id AND bg.Lang = 'Bg'
  LEFT JOIN RecipeTranslations en ON en.RecipeId = r.Id AND en.Lang = 'En'
  LEFT JOIN RecipeTranslations fi ON fi.RecipeId = r.Id AND fi.Lang = 'Fi'
  WHERE r.DeletedAt IS NULL
), m AS (
  SELECT d.Dish, t.*,
         CASE WHEN t.Visibility = 'Public' AND t.StBg IN ('Source','Reviewed')
                   AND t.StEn IN ('Source','Reviewed') AND t.StFi IN ('Source','Reviewed') THEN 1 ELSE 0 END AS Listed,
         ROW_NUMBER() OVER (PARTITION BY d.Dish ORDER BY
             CASE WHEN t.Visibility = 'Public' THEN 0 ELSE 1 END, t.HasPhoto DESC,
             CASE WHEN t.TitleBg LIKE d.Pattern THEN LEN(t.TitleBg) ELSE 999 END, t.Ingredients) AS Rn,
         COUNT(*) OVER (PARTITION BY d.Dish) AS Matches
  FROM @dish d JOIN t ON t.TitleBg LIKE d.Pattern
)
SELECT Dish, Matches, Rn, Listed, Visibility, HasPhoto, Origin, Cuisine, Course, Minutes, Ingredients,
       StBg, StEn, StFi, Slug, TitleBg, TitleEn
FROM m WHERE Rn <= 5 ORDER BY Dish, Rn;
