@description('Company prefix used across resource names, for example mrsoftware.')
param companyName string

@description('Environment this budget belongs to, for example prod.')
param environment string

@description('Action group that receives the threshold notifications. Reuses the API alert group so cost warnings reach the same superadmin mailboxes as health alerts.')
param actionGroupId string

@description('Monthly cost ceiling, expressed in the billing currency of the subscription — NOT necessarily DKK. Verify the subscription currency before trusting the number. The default leaves headroom above the ~534/month lean production baseline so the budget alarms on a runaway rather than on normal operation.')
@minValue(1)
param monthlyAmount int = 800

// Platform controls the shared workspace's quota and retention. Check actual
// ingestion in the platform resource group separately from this workload budget.

@description('First day of the month the budget starts measuring from. Frozen in time: Azure rejects changing the start date of an existing budget (400 "Start date of budgets cannot be updated"), so this must be a fixed value — never utcNow(), which shifts every month and breaks redeploys. Only move it forward by deleting the budget in Azure first, then bumping this value in a dedicated PR.')
param startDate string = '2026-08-01'

var normalizedEnvironment = toLower(environment)

/*
  Cost alerting is deliberately separate from the health alerts in monitoring.bicep.
  Those watch whether the API is up; this watches whether it is affordable. They share
  only the action group, so a change to one cannot silently reshape the other.

  Actual thresholds tell you what already happened. The forecasted one is the useful
  one day to day: it fires when Azure projects the month to end over budget, which is
  early enough to act on. A fresh subscription has no history to forecast from, so
  expect the forecast notification to stay quiet for the first billing period.
*/
resource monthlyCostBudget 'Microsoft.Consumption/budgets@2023-05-01' = {
  name: take('budget-${companyName}-${normalizedEnvironment}-monthly', 63)
  properties: {
    category: 'Cost'
    amount: monthlyAmount
    timeGrain: 'Monthly'
    timePeriod: {
      startDate: startDate
    }
    notifications: {
      Actual_50_Percent: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 50
        thresholdType: 'Actual'
        contactGroups: [
          actionGroupId
        ]
        contactEmails: []
        contactRoles: []
      }
      Actual_80_Percent: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 80
        thresholdType: 'Actual'
        contactGroups: [
          actionGroupId
        ]
        contactEmails: []
        contactRoles: []
      }
      Actual_100_Percent: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 100
        thresholdType: 'Actual'
        contactGroups: [
          actionGroupId
        ]
        contactEmails: []
        contactRoles: []
      }
      Forecasted_100_Percent: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 100
        thresholdType: 'Forecasted'
        contactGroups: [
          actionGroupId
        ]
        contactEmails: []
        contactRoles: []
      }
    }
  }
}

output BUDGET_ID string = monthlyCostBudget.id
output BUDGET_AMOUNT int = monthlyAmount
