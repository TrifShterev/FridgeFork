// Self-hosted fonts (keeps the CSP at 'self'). Each weight file declares unicode-range per subset,
// so the browser downloads only the subsets a page actually uses.
// Fraunces + DM Sans: latin and latin-ext only.
import '@fontsource/fraunces/500.css';
import '@fontsource/fraunces/500-italic.css';
import '@fontsource/fraunces/600.css';
import '@fontsource/fraunces/700-italic.css';
import '@fontsource/dm-sans/400.css';
import '@fontsource/dm-sans/500.css';
import '@fontsource/dm-sans/600.css';
import '@fontsource/dm-sans/700.css';
import '@fontsource/dm-sans/800.css';
// Cyrillic fallbacks for Bulgarian (only the Cyrillic subsets: Latin text keeps Fraunces / DM Sans).
import '@fontsource/lora/cyrillic-500.css';
import '@fontsource/lora/cyrillic-500-italic.css';
import '@fontsource/lora/cyrillic-600.css';
import '@fontsource/lora/cyrillic-700-italic.css';
import '@fontsource/manrope/cyrillic-400.css';
import '@fontsource/manrope/cyrillic-500.css';
import '@fontsource/manrope/cyrillic-600.css';
import '@fontsource/manrope/cyrillic-700.css';
import '@fontsource/manrope/cyrillic-800.css';
