import type { AnalyticsResponse } from '../../leader-analysis/powerBiAnalytics';

export const calculateEconomicsKpis = (rows: AnalyticsResponse['workHours']) => {
  const totalHours = rows.reduce((sum, row) => sum + (row.hours ?? 0), 0);
  const pricedHours = rows.reduce((sum, row) => sum + (row.billableAmount !== null ? (row.hours ?? 0) : 0), 0);
  const totalBillable = rows.reduce((sum, row) => sum + (row.billableAmount ?? 0), 0);
  const unpricedHours = Math.max(0, totalHours - pricedHours);
  const pricingCoverage = totalHours > 0 ? pricedHours / totalHours : 0;
  const averageBillableRate = pricedHours > 0 ? totalBillable / pricedHours : 0;

  return { totalHours, pricedHours, unpricedHours, totalBillable, pricingCoverage, averageBillableRate };
};
