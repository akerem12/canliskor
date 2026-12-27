export type Theme = 'dark' | 'light'

/** Also read by the script in index.html, which applies the theme before the first paint. */
export const ThemeStorageKey = 'canliskor.theme.v1'

/** The browser's own bars (mobile address bar) take the colour of the header below them. */
export const themeColors: Record<Theme, string> = { dark: '#161719', light: '#ffffff' }

/** The theme picked earlier; dark, the site's own look, if none was. */
export const initialTheme = (stored: string | null): Theme => (stored === 'light' ? 'light' : 'dark')

export const otherTheme = (theme: Theme): Theme => (theme === 'dark' ? 'light' : 'dark')
