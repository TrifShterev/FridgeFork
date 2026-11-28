# FridgeFork Kitchen

FridgeFork turns what is already in your fridge into recipes and three-course menus. This system is the cosy, playful kitchen look: blush and cream surfaces, navy ink, one berry action colour, real food photos, and results that arrive as **order tickets hanging on a kitchen rail** after you **ring the bell and spin the fork**.

Use it for the web app (desktop with a sidebar) and the phone app (floating tab bar). The full screen template lives on the canvas *FridgeFork — Design template*.

## Content fundamentals

- **Voice:** a friendly cook talking across the counter. Second person, short sentences, kitchen words: “Order up!”, “Ring the bell.”, “Your 9 products are on the pass.”
- **Count honestly:** “Uses 3 of your products”, “Missing: Basil”, “4 of 5 recipe spins left today”, “3 of 8 bought”. Never vague marketing numbers.
- **Never nag guests.** Say plainly what needs an account: “Spinning, saving and the shopping list need a free account.”
- **Meta lines** use a middle dot: `Main · 25 min · Easy`. Ticket headers are uppercase mono: `#01 · MAIN · EASY` with the time on the right.
- **Plan limits come from the server** (`GET /plans`): Free 1 spin of each a day, 1 saved recipe and menu; Pro 5 spins, 3 saved, 3 menus you build, 2 cookbooks, 14-day planner, 1 extra fridge; Premium no spin limit, 99 of everything, 366-day planner, 3 extra fridges.
- **Three languages:** English, Български, Suomi. All four families (Nunito, Nunito Sans, Caveat, IBM Plex Mono) include Cyrillic. Let titles wrap; Finnish and Bulgarian run 20–40% longer.

## Visual foundations

**Colour.** Neutral-first and warm: `surface-page` behind everything, `surface-card` white for cards and tickets, `surface-blush` for the Spin the Fork hero. Text is always `ink`, secondary text `ink-muted`. **`berry` is the one action colour**: primary buttons, ticket clips, the spinning fork, links. Pastel card grounds each own a job and pair with an ink of the same hue:

| Ground | Ink | Job |
| --- | --- | --- |
| `lavender` | `lavender-ink` | Fridge, SnapMyFridge |
| `mint` | `mint-ink` | Meal planner, “in your fridge”, success |
| `peach` | `peach-ink` | Shopping list, missing items, notices |
| `rose` | `berry-deep` | My Kitchen counts |

`gold` is for the hand bell, BETA stickers and the camera flash only. Fork-o-meter forks use `gold-deep` and always sit beside the number.

**Type.** `display` (Nunito 900) for headings, `body` (Nunito Sans) for everything else, `ticket` (IBM Plex Mono) for anything printed on a ticket, `script` (Caveat) only for hand-written notes like *Ring it!* and *Say cheese, fridge!*.

**Shape.** Soft and round: `radius-xl` cards, `radius-2xl` heroes, `radius-pill` buttons and chips, `radius-md` inputs. Borders are 1px `line`. Elevation is a soft berry-tinted shadow, never grey.

**Tickets.** Results are paper tickets: white, 8px zigzag bottom edge (clip-path), a dashed perforation under the mono header, a berry clip on top, and a slight tilt (−1.4°, +1.2°, −0.7°) so a row looks hung by hand. They hang from a 12px steel rail. Up to 3 per spin. Hover straightens a ticket.

**Imagery.** Real, appetising food photos: tickets (square, `radius-md`), heroes (masked to fade into the blush at both sides), the SnapMyFridge instant photo. No illustrations of food; the hand bell and fork are the only drawings.

**Motion.** Every animation stops under `prefers-reduced-motion`.
- The **hand bell** swings when hovered; clicking it spins.
- The **fork loader** spins three turns and settles while messages roll: “Opening the fridge… Asking the eggs… Sniffing the cheese… Waking up the kale… Order up!”
- The **ticket printer** (cream, never black) prints the order while the fork spins; then the tickets drop onto the rail one by one.
- **SnapMyFridge** flashes the photo and pops the found products out as stickers. No detection boxes.

**Layout.** Desktop: 256px sidebar (`surface-side`), content max ~1180px, 20px section gaps. Phone: 390px wide, header with title or logo, floating tab bar (Home, Fridge, Suggestions, Search, More).

## Iconography

Line icons, 1.8px stroke at 20px, in `currentColor`: home, fridge, dice (spin), calendar, book, cart, pen, leaf, search, camera, fork, cloche (menus), clock, heart (save), comment, print, trash. No emoji anywhere.

## Accessibility

- Text pairs pass 4.5:1 (see each token’s note). `gold` and `gold-deep` are never text.
- Text fields use `control-border` (3.3:1). The first mockups used #c9b8bd (1.9:1); it fails and was replaced.
- Touch targets are at least 40px, primary actions 48–54px.
- Status is never colour alone: ✓, “Missing:”, “Expires tomorrow” always spell it out.
