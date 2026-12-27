import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import './fonts.css'
import './index.css'
import App from './App.tsx'
import { AccountDataProvider } from './account/AccountDataProvider'
import { AccountLanguage } from './account/AccountLanguage'
import { AuthProvider } from './account/AuthProvider'
import { watchForLinkToken } from './account/linkToken'
import { TransferProvider } from './account/TransferProvider'
import { ErrorBoundary } from './components/ErrorBoundary'
import { FavoritesProvider } from './favorites/FavoritesProvider'
import { I18nProvider } from './i18n/I18nProvider'
import { askForToday } from './live/firstDay'
import { preloadPage } from './pages'
import { PlayerProfileProvider } from './players/PlayerProfileProvider'
import { routeFromSearch } from './route'

// Before anything else reads or shows the address.
watchForLinkToken()
if (!new URLSearchParams(window.location.search).has('date')) askForToday()
preloadPage(routeFromSearch(window.location.search))

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <ErrorBoundary>
      <I18nProvider>
        <AuthProvider>
          <AccountDataProvider>
            <AccountLanguage>
              <TransferProvider>
                <FavoritesProvider>
                  <PlayerProfileProvider>
                    <App />
                  </PlayerProfileProvider>
                </FavoritesProvider>
              </TransferProvider>
            </AccountLanguage>
          </AccountDataProvider>
        </AuthProvider>
      </I18nProvider>
    </ErrorBoundary>
  </StrictMode>,
)
