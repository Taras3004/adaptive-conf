import { ApplicationConfig, inject, provideAppInitializer, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideRouter } from '@angular/router';
import { routes } from './app.routes';
import { CommandHandler } from './core/services/command-handler';
import { ControlChannel } from './core/services/control-channel';
import { StatsCollector } from './core/services/stats-collector';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideRouter(routes),
    // Ланцюжок BackendHubClient → CommandHandler → PeerManager, площина керування і збір метрик
    // створюються одразу, до першого повідомлення від бекенду
    provideAppInitializer(() => {
      inject(CommandHandler);
      inject(ControlChannel);
      inject(StatsCollector);
    }),
  ],
};
