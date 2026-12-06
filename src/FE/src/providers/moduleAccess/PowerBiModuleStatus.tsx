import type { useCustomerFeatures } from './useCustomerFeatures';

export function PowerBiModuleStatus({ state }: { state: ReturnType<typeof useCustomerFeatures> }) {
  const { query, available } = state;
  const current = !query.isError ? query.data : undefined;
  return (
    <section id="power-bi-module-status" className="leader-analysis-card" aria-labelledby="power-bi-module-heading"
      data-state={query.isPending ? 'loading' : query.isError ? 'unavailable' : available ? 'enabled' : 'disabled'}>
      <div className="leader-analysis-card__header">
        <h3 id="power-bi-module-heading">Power BI-rapportering</h3>
        <p id="power-bi-module-state" role="status" aria-live="polite">
          {query.isPending ? 'Henter modulstatus…' : query.isError ? 'Modulet kan ikke kontrolleres lige nu.' : available ? 'Tilgængelig i dette arbejdsområde.' : 'Slået fra for dette arbejdsområde.'}
        </p>
        <p>Valget styres i Authy. Dine arbejdsdata og øvrige funktioner er stadig tilgængelige.</p>
        <div style={{ display: 'flex', flexWrap: 'wrap', gap: '0.75rem', alignItems: 'center' }}>
          {current && <a id="power-bi-manage-modules" className="btn btn-secondary" href={current.managementUrl} target="_blank" rel="noopener noreferrer">Administrér moduler i Authy</a>}
          <button id="power-bi-check-modules" className="btn btn-secondary" type="button" disabled={query.isFetching}
            onClick={() => { void query.refetch(); }}>Kontrollér igen</button>
        </div>
      </div>
    </section>
  );
}
