import { ApplicationConfig, inject, provideAppInitializer, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideRouter } from '@angular/router';
import { routes } from './app.routes';
import { CommandHandler } from './core/services/command-handler';
import { ControlChannel } from './core/services/control-channel';
import { FailoverProbe } from './core/services/failover-probe';
import { StatsCollector } from './core/services/stats-collector';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideRouter(routes),
    // Ланцюжок BackendHubClient → CommandHandler → PeerManager, площина керування, збір метрик і вимірювання failover
    // створюються одразу, до першого повідомлення від бекенду
    provideAppInitializer(() => {
      inject(CommandHandler);
      inject(ControlChannel);
      inject(StatsCollector);
      inject(FailoverProbe);
    }),
  ],
};
