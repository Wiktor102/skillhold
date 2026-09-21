import { BrowserRouter, Navigate, Route, Routes } from 'react-router-dom';
import { AppLayout } from './components/AppLayout';
import { LibraryPage } from './pages/LibraryPage';
import { NotFoundPage } from './pages/NotFoundPage';
import { UnavailablePage } from './pages/UnavailablePage';

export function AppRoutes() {
  return (
    <Routes>
      <Route element={<AppLayout />}>
        <Route index element={<LibraryPage />} />
        <Route path="library" element={<Navigate replace to="/" />} />
        <Route
          path="devices"
          element={
            <UnavailablePage
              description="Device enrollment and delivery status from the server."
              name="Devices"
            />
          }
        />
        <Route
          path="activity"
          element={
            <UnavailablePage
              description="A server-backed record of library and delivery changes."
              name="Activity"
            />
          }
        />
        <Route
          path="settings"
          element={
            <UnavailablePage
              description="Account and server configuration for this installation."
              name="Settings"
            />
          }
        />
        <Route path="*" element={<NotFoundPage />} />
      </Route>
    </Routes>
  );
}

export function App() {
  return (
    <BrowserRouter>
      <AppRoutes />
    </BrowserRouter>
  );
}
