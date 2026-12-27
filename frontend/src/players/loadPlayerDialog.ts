/** The window with a player's profile, fetched the first time one is opened. */
export const loadPlayerDialog = () => import('./PlayerProfileDialog').then(file => file.PlayerProfileDialog)
