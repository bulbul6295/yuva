import { initializeApp } from 'firebase/app';
import { browserSessionPersistence, connectAuthEmulator, initializeAuth } from 'firebase/auth';
import { connectDatabaseEmulator, getDatabase } from 'firebase/database';

export function connectYuva(env) {
  const live = {
    projectId: env.VITE_FIREBASE_PROJECT_ID,
    apiKey: env.VITE_FIREBASE_API_KEY,
    authDomain: env.VITE_FIREBASE_AUTH_DOMAIN,
    databaseURL: env.VITE_FIREBASE_DATABASE_URL,
    appId: env.VITE_FIREBASE_APP_ID,
  };
  const demo = !Object.values(live).some(Boolean);
  if (!demo && (!Object.values(live).every(Boolean) || new URL(live.databaseURL).protocol !== 'https:')) {
    throw new Error('Canlı Firebase ayarları eksik veya veritabanı adresi HTTPS kullanmıyor.');
  }

  const app = initializeApp(demo ? {
    projectId: 'demo-yuva',
    apiKey: 'demo-yuva',
    databaseURL: 'https://demo-yuva-default-rtdb.firebaseio.com',
  } : live);
  const auth = initializeAuth(app, { persistence: browserSessionPersistence });
  const database = getDatabase(app);
  if (demo) {
    connectAuthEmulator(auth, 'http://127.0.0.1:9099', { disableWarnings: true });
    connectDatabaseEmulator(database, '127.0.0.1', 9000);
  }
  return { auth, database, demo };
}
