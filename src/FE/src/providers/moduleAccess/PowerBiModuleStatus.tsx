import type { useCustomerFeatures } from './useCustomerFeatures';
import './PowerBiModuleStatus.css';

export function PowerBiModuleStatus({ state }: { state: ReturnType<typeof useCustomerFeatures> }) {
  const { query, available } = state;
  const current = !query.isError ? query.data : undefined;
  return (
    <section id="power-bi-module-status" className="power-bi-module-status" aria-labelledby="power-bi-module-heading"
      data-state={query.isPending ? 'loading' : query.isError ? 'unavailable' : available ? 'enabled' : 'disabled'}>
      <div className="power-bi-module-status-copy">
        <h3 id="power-bi-module-heading">Power BI-rapportering</h3>
        <p id="power-bi-module-state" role="status" aria-live="polite">
          {query.isPending ? 'Henter modulstatus…' : query.isError ? 'Modulet kan ikke kontrolleres lige nu.' : available ? 'Tilgængelig i dette arbejdsområde.' : 'Slået fra for dette arbejdsområde.'}
        </p>
        <p>Valget styres i Authy. Dine arbejdsdata og øvrige funktioner er stadig tilgængelige.</p>
        <div className="power-bi-module-status-actions">
          {current && <a id="power-bi-manage-modules" className="btn btn-secondary" href={current.managementUrl} target="_blank" rel="noopener noreferrer">Administrér moduler i Authy</a>}
          <button id="power-bi-check-modules" className="btn btn-secondary" type="button" disabled={query.isFetching}
            onClick={() => { void query.refetch(); }}>Kontrollér igen</button>
        </div>
      </div>
    </section>
  );
}
