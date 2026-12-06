import { useTranslation } from 'react-i18next';
import type { AiCompatibilityIssueDto } from '../../../api/generated/model/aiCompatibilityIssueDto';
import { AiIssueSeverity } from '../../../api/generated/model/aiIssueSeverity';
import type { AiModelTestRunDto } from '../../../api/generated/model/aiModelTestRunDto';
import styles from './Ai.module.css';
import { issueMessage, testErrorMessage, useAiFormat } from './aiShared';

/** Compatibility findings: errors in red, warnings in amber. Plain text only. */
export function IssueList({ issues, 'data-cy': dataCy }: { issues: readonly AiCompatibilityIssueDto[]; 'data-cy': string }) {
  const { t } = useTranslation();
  if (issues.length === 0) return null;
  return (
    <ul className={styles.issues} aria-label={t('admin.ai.issues.label')} data-cy={dataCy}>
      {issues.map((issue, index) => {
        const error = issue.severity === AiIssueSeverity.error;
        return (
          <li
            key={`${issue.code}-${issue.slug ?? ''}-${String(index)}`}
            className={`${styles.issue} ${error ? styles.issueError : styles.issueWarning}`}
            data-cy={error ? 'admin-ai-issue-error' : 'admin-ai-issue-warning'}
          >
            <span>{error ? t('admin.ai.issues.error') : t('admin.ai.issues.warning')}</span>
            {': '}
            {issueMessage(t, issue)}
          </li>
        );
      })}
    </ul>
  );
}

/** One test run: pass or fail, latency, cost and (on failure) the translated reason. */
export function TestRunSummary({ run, 'data-cy': dataCy }: { run: AiModelTestRunDto; 'data-cy': string }) {
  const { t } = useTranslation();
  const format = useAiFormat();
  return (
    <span data-cy={dataCy}>
      <span className={run.passed ? styles.pass : styles.fail} data-cy={`${dataCy}-status`}>
        {run.passed ? t('admin.ai.test.passed') : t('admin.ai.test.failed')}
      </span>
      {' · '}
      {format.dateTime(run.createdAt)}
      {' · '}
      {format.duration(run.latencyMs)}
      {' · '}
      {format.money(run.costUsd)}
      {run.ingredientAccuracy === null ? null : ` · ${t('admin.ai.test.accuracy', { value: format.percent(run.ingredientAccuracy) })}`}
      {run.passed ? null : ` · ${testErrorMessage(t, run.errorCode)}`}
    </span>
  );
}
