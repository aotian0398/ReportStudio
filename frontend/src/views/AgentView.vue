<template>
  <div class="rs-page agent-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">{{ $t('AI 助手') }}</h1>
        <p class="rs-page-subtitle">
          {{ $t('用自然语言建模、解读指标和看板、生成模板初稿，或直接提问取数；数字始终由 ReportStudio 引擎计算。') }}
        </p>
      </div>
      <div class="rs-page-actions">
        <v-chip v-if="status?.configured && status.model" size="small" variant="tonal" color="primary">
          {{ status.model }}
        </v-chip>
        <v-btn variant="outlined" prepend-icon="mdi-clipboard-pulse-outline" @click="openInspections">
          {{ $t('巡检报告') }}
        </v-btn>
        <v-btn variant="outlined" prepend-icon="mdi-lightbulb-on-outline" @click="openSkills">
          {{ $t('技能库') }}
        </v-btn>
        <v-btn
          variant="outlined"
          prepend-icon="mdi-delete-sweep-outline"
          :disabled="!messages.length || sending || historyLoading"
          @click="clearChat"
        >
          {{ $t('清空对话') }}
        </v-btn>
      </div>
    </div>

    <v-alert v-if="statusError" type="error" variant="tonal" class="mb-4">{{ statusError }}</v-alert>
    <v-alert v-else-if="status && !status.enabled" type="warning" variant="tonal" class="mb-4">
      {{ $t('AI 助手已关闭。') }}
    </v-alert>
    <v-alert v-else-if="status && !status.configured" type="info" variant="tonal" class="mb-4">
      <div class="font-weight-medium">{{ $t('AI 助手尚未配置模型') }}</div>
      <div class="text-body-2 mt-1">
        {{ $t('请配置环境变量 Agent__BaseUrl、Agent__ApiKey、Agent__Model 后重启服务。兼容 OpenAI Chat Completions 接口的服务均可使用。') }}
      </div>
    </v-alert>
    <v-alert v-if="historyError" type="warning" variant="tonal" class="mb-4">{{ historyError }}</v-alert>

    <div class="agent-context">
      <v-select
        v-model="projectFilter"
        :items="projectOptions"
        :item-title="projectFilterTitle"
        :label="$t('当前项目')"
        density="compact"
        variant="outlined"
        hide-details
        prepend-inner-icon="mdi-folder-outline"
        class="agent-project-select"
        @update:model-value="onProjectChange"
      />
      <span class="text-caption rs-muted">
        {{
          projectFilter === ALL_PROJECTS
            ? $t('未限定项目：助手会按问题中提到的项目名筛选。')
            : $t('助手会优先使用该项目的数据源、度量值与表格。')
        }}
      </span>
      <v-switch
        v-model="workflowMode"
        :label="$t('深度模式')"
        :title="$t('先规划再执行并复核，模型调用次数更多')"
        color="primary"
        density="compact"
        hide-details
        class="agent-workflow-toggle"
        @update:model-value="persistWorkflowMode"
      />
      <v-switch
        v-if="sqlOutputAllowed"
        v-model="showSql"
        :label="$t('显示 SQL')"
        color="primary"
        density="compact"
        hide-details
        class="agent-sql-toggle"
        @update:model-value="persistShowSql"
      />
    </div>

    <v-card variant="outlined" class="agent-card">
      <div ref="scrollEl" class="agent-scroll">
        <div v-if="historyLoading" class="agent-history-loading">
          <v-progress-circular indeterminate size="22" width="2" color="primary" />
          <span>{{ $t('正在加载对话历史…') }}</span>
        </div>
        <div v-else-if="!messages.length" class="agent-welcome">
          <v-icon icon="mdi-robot-outline" size="44" color="primary" />
          <h2 class="agent-welcome-title">{{ $t('有什么可以帮你？') }}</h2>
          <p class="agent-welcome-text">
            {{ $t('可以让我查看工作区、分析数据、设计指标或表格、生成模板初稿。') }}
          </p>
          <div class="agent-suggestions">
            <button
              v-for="(item, index) in suggestions"
              :key="index"
              type="button"
              class="agent-suggestion"
              :disabled="!canSend"
              @click="send(t(item.prompt))"
            >
              <v-icon :icon="item.icon" size="18" />
              <span>{{ $t(item.title) }}</span>
            </button>
          </div>
        </div>

        <div
          v-for="msg in messages"
          :key="msg.id"
          class="agent-msg"
          :class="'agent-msg-' + msg.role"
        >
          <div class="agent-avatar" :class="'agent-avatar-' + msg.role">
            <v-icon :icon="msg.role === 'user' ? 'mdi-account-outline' : 'mdi-robot-outline'" size="18" />
          </div>
          <div class="agent-bubble">
            <template v-if="msg.role === 'user'">
              <div class="agent-user-text">{{ msg.content }}</div>
              <div v-if="msg.attachments?.length" class="agent-user-attachments">
                <span v-for="(att, attIndex) in msg.attachments" :key="attIndex" class="agent-user-attachment">
                  <v-icon :icon="att.kind === 'document' ? 'mdi-file-document-outline' : 'mdi-image-outline'" size="14" />
                  {{ att.name }}
                </span>
              </div>
            </template>
            <template v-else>
              <div v-if="msg.pending" class="agent-thinking">
                <v-progress-circular indeterminate size="16" width="2" />
                <span>{{ $t('正在思考并调用工具…') }}</span>
              </div>
              <div v-if="msg.content" class="agent-answer" v-html="renderMarkdown(msg.content)"></div>
              <details v-if="msg.workflow" class="agent-workflow" open>
                <summary>
                  <v-icon icon="mdi-sitemap-outline" size="16" color="primary" />
                  <span class="agent-step-title">{{ $t('规划与复核') }}</span>
                  <span class="agent-step-summary">
                    {{ $t('{steps} 个计划步骤 · {iterations} 轮执行 · 复核：{verdict}', {
                      steps: msg.workflow.plan?.steps?.length || 0,
                      iterations: msg.workflow.iterations || 0,
                      verdict: workflowVerdictLabel(msg.workflow.review?.verdict),
                    }) }}
                  </span>
                </summary>
                <div class="workflow-body">
                  <div v-if="msg.workflow.phases?.length" class="workflow-phases">
                    <v-chip
                      v-for="(phase, phaseIndex) in msg.workflow.phases"
                      :key="phaseIndex"
                      size="x-small"
                      variant="tonal"
                      :color="phase.status === 'warning' || phase.status === 'fallback' ? 'warning' : 'primary'"
                      :title="phase.summary || ''"
                    >
                      {{ workflowPhaseLabel(phase.name) }} · {{ phase.elapsedMs || 0 }} ms
                    </v-chip>
                  </div>
                  <div class="workflow-section">
                    <div class="workflow-section-title">{{ $t('计划') }}<span v-if="msg.workflow.plan?.goal"> · {{ msg.workflow.plan.goal }}</span></div>
                    <ol v-if="msg.workflow.plan?.steps?.length" class="workflow-steps">
                      <li v-for="(step, stepIndex) in msg.workflow.plan.steps" :key="stepIndex">
                        <span class="font-weight-medium">{{ step.title }}</span>
                        <span v-if="step.toolHint" class="rs-muted"> · {{ step.toolHint }}</span>
                        <div v-if="step.acceptance" class="workflow-step-note">{{ step.acceptance }}</div>
                      </li>
                    </ol>
                    <div v-if="msg.workflow.plan?.risks?.length" class="workflow-step-note">
                      {{ $t('风险提示') }}：{{ msg.workflow.plan.risks.join('；') }}
                    </div>
                  </div>
                  <div class="workflow-section">
                    <div class="workflow-section-title">{{ $t('复核') }} · {{ workflowVerdictLabel(msg.workflow.review?.verdict) }}</div>
                    <ul v-if="msg.workflow.review?.issues?.length" class="review-list">
                      <li v-for="(issue, issueIndex) in msg.workflow.review.issues" :key="issueIndex">{{ issue }}</li>
                    </ul>
                    <div v-if="msg.workflow.review?.revisionInstructions" class="workflow-step-note">
                      {{ $t('修订意见') }}：{{ msg.workflow.review.revisionInstructions }}
                    </div>
                    <div v-if="msg.workflow.review?.error" class="workflow-step-note">{{ msg.workflow.review.error }}</div>
                    <div v-if="!msg.workflow.review?.issues?.length && !msg.workflow.review?.error" class="workflow-step-note">
                      {{ $t('未发现需要修订的问题。') }}
                    </div>
                  </div>
                </div>
              </details>
              <div v-if="msg.steps?.length" class="agent-steps">
                <details
                  v-for="(step, stepIndex) in msg.steps"
                  :key="stepIndex"
                  class="agent-step"
                  :class="{ 'agent-step-error': step.status === 'error' }"
                >
                  <summary>
                    <v-icon
                      :icon="step.status === 'error' ? 'mdi-alert-circle-outline' : 'mdi-check-circle-outline'"
                      size="16"
                      :color="step.status === 'error' ? 'error' : 'success'"
                    />
                    <span class="agent-step-title">{{ $t(step.title || step.name) }}</span>
                    <span v-if="step.summary" class="agent-step-summary">{{ step.summary }}</span>
                  </summary>
                  <div class="agent-step-body">
                    <div class="agent-step-label">{{ $t('参数') }}</div>
                    <pre>{{ prettyStep(step.arguments) }}</pre>
                    <template v-if="step.result !== undefined && step.result !== null">
                      <div class="agent-step-label">{{ $t('结果') }}</div>
                      <pre>{{ prettyStep(step.result) }}</pre>
                    </template>
                  </div>
                </details>
              </div>

              <div v-for="artifact in msg.artifacts || []" :key="artifact.id" class="agent-artifact">
                <template v-if="artifact.kind === 'definitionDraft'">
                  <div class="artifact-head">
                    <v-icon icon="mdi-pencil-ruler-outline" size="18" color="primary" />
                    <div class="artifact-title">{{ artifact.title }}</div>
                    <v-chip size="x-small" variant="tonal" color="primary">
                      {{ $t(definitionKindLabel(artifact.data?.definitionKind)) }}
                    </v-chip>
                  </div>
                  <div v-if="artifact.summary" class="artifact-summary">{{ artifact.summary }}</div>
                  <div v-if="artifact.data?.definitionKind === 'dashboard'" class="draft-layout-preview">
                    <div class="draft-layout-title">{{ $t('布局预览（起始画布，按当前坐标）') }}</div>
                    <svg
                      class="draft-layout-svg"
                      :viewBox="draftLayoutViewBox(artifact.data?.definition)"
                      preserveAspectRatio="xMidYMid meet"
                      role="img"
                      :aria-label="$t('布局预览')"
                    >
                      <rect
                        class="draft-layout-canvas"
                        x="0"
                        y="0"
                        :width="draftLayoutSize(artifact.data?.definition).w"
                        :height="draftLayoutSize(artifact.data?.definition).h"
                        rx="10"
                      />
                      <g v-for="card in draftLayoutCards(artifact.data?.definition)" :key="card.id">
                        <title>{{ card.full }}</title>
                        <rect class="draft-layout-card" :x="card.x" :y="card.y" :width="card.w" :height="card.h" rx="8" />
                        <text class="draft-layout-label" :x="card.x + 10" :y="card.y + 26">{{ card.label }}</text>
                      </g>
                    </svg>
                  </div>
                  <details class="artifact-details">
                    <summary>{{ $t('查看定义 JSON') }}</summary>
                    <pre>{{ pretty(artifact.data?.definition) }}</pre>
                  </details>
                  <div class="artifact-actions">
                    <v-btn
                      size="small"
                      color="primary"
                      variant="flat"
                      :loading="!!artifactState[artifact.id]?.busy"
                      :disabled="!!artifactState[artifact.id]?.ok"
                      @click="saveDefinition(artifact)"
                    >
                      {{ $t('确认并保存') }}
                    </v-btn>
                    <v-btn
                      v-if="!artifactState[artifact.id]?.ok"
                      size="small"
                      variant="text"
                      :disabled="!!artifactState[artifact.id]?.busy"
                      @click="cancelArtifact(msg, artifact)"
                    >
                      {{ $t('取消') }}
                    </v-btn>
                    <span v-if="artifactState[artifact.id]?.ok" class="artifact-ok">
                      <v-icon icon="mdi-check-circle-outline" size="16" />
                      {{ artifactState[artifact.id]?.message }}
                      <router-link :to="artifactState[artifact.id]?.link || '/'">{{ $t('去查看') }}</router-link>
                    </span>
                    <span v-else-if="artifactState[artifact.id]?.ok === false" class="artifact-fail">
                      {{ artifactState[artifact.id]?.message }}
                    </span>
                  </div>
                </template>

                <template v-else-if="artifact.kind === 'templateDraft'">
                  <div class="artifact-head">
                    <v-icon icon="mdi-file-word-outline" size="18" color="primary" />
                    <div class="artifact-title">{{ artifact.title }}</div>
                    <v-chip size="x-small" variant="tonal" color="teal">
                      {{ (artifact.data?.format || '').toUpperCase() }}
                    </v-chip>
                  </div>
                  <div v-if="artifact.summary" class="artifact-summary">{{ artifact.summary }}</div>
                  <div class="text-caption rs-muted">
                    {{ artifact.data?.fileName }} · {{ artifact.data?.bytes }} bytes
                  </div>
                  <details v-if="artifact.data?.format === 'html'" class="artifact-details">
                    <summary>{{ $t('查看 HTML 初稿') }}</summary>
                    <pre>{{ artifact.data?.content }}</pre>
                  </details>
                  <div class="artifact-actions">
                    <v-btn
                      size="small"
                      variant="outlined"
                      prepend-icon="mdi-download-outline"
                      @click="downloadTemplateDraft(artifact)"
                    >
                      {{ $t('下载初稿') }}
                    </v-btn>
                    <v-btn
                      size="small"
                      color="primary"
                      variant="flat"
                      :loading="!!artifactState[artifact.id]?.busy"
                      :disabled="!!artifactState[artifact.id]?.ok"
                      @click="saveTemplateDraft(artifact)"
                    >
                      {{ $t('保存为模板') }}
                    </v-btn>
                    <v-btn
                      v-if="!artifactState[artifact.id]?.ok"
                      size="small"
                      variant="text"
                      :disabled="!!artifactState[artifact.id]?.busy"
                      @click="cancelArtifact(msg, artifact)"
                    >
                      {{ $t('取消') }}
                    </v-btn>
                    <span v-if="artifactState[artifact.id]?.ok" class="artifact-ok">
                      <v-icon icon="mdi-check-circle-outline" size="16" />
                      {{ artifactState[artifact.id]?.message }}
                      <router-link to="/templates">{{ $t('去模板列表') }}</router-link>
                    </span>
                    <span v-else-if="artifactState[artifact.id]?.ok === false" class="artifact-fail">
                      {{ artifactState[artifact.id]?.message }}
                    </span>
                  </div>
                </template>

                <template v-else-if="artifact.kind === 'dataResult'">
                  <div class="artifact-head">
                    <v-icon icon="mdi-table-large" size="18" color="primary" />
                    <div class="artifact-title">{{ artifact.title || $t('查询结果') }}</div>
                  </div>
                  <div v-if="artifact.summary" class="artifact-summary">{{ artifact.summary }}</div>
                  <div v-if="showSqlActive && artifact.data?.sql" class="agent-sql"><code>{{ artifact.data.sql }}</code></div>
                  <div v-if="artifact.data?.rows?.length" class="agent-table-wrap">
                    <table class="agent-data-table">
                      <thead>
                        <tr>
                          <th v-for="column in artifact.data.columns || []" :key="column.name">{{ column.name }}</th>
                        </tr>
                      </thead>
                      <tbody>
                        <tr v-for="(row, rowIndex) in artifact.data.rows" :key="rowIndex">
                          <td v-for="(cell, cellIndex) in row" :key="cellIndex">{{ displayValue(cell) }}</td>
                        </tr>
                      </tbody>
                    </table>
                  </div>
                  <div v-else class="text-caption rs-muted">{{ $t('查询没有返回行。') }}</div>
                  <div v-if="artifact.data?.truncated" class="text-caption rs-muted mt-1">
                    {{ $t('结果已截断。') }}
                  </div>
                  <div v-if="artifact.data?.columns?.length && artifact.data?.rows?.length" class="artifact-actions">
                    <v-btn
                      size="small"
                      variant="outlined"
                      prepend-icon="mdi-file-excel-outline"
                      :loading="artifactState[artifact.id]?.exporting === 'xlsx'"
                      :disabled="!!artifactState[artifact.id]?.exporting"
                      @click="exportDataResult(artifact, 'xlsx')"
                    >
                      {{ $t('导出 Excel') }}
                    </v-btn>
                    <v-btn
                      size="small"
                      variant="outlined"
                      prepend-icon="mdi-file-delimited-outline"
                      :loading="artifactState[artifact.id]?.exporting === 'csv'"
                      :disabled="!!artifactState[artifact.id]?.exporting"
                      @click="exportDataResult(artifact, 'csv')"
                    >
                      {{ $t('导出 CSV') }}
                    </v-btn>
                    <span v-if="artifactState[artifact.id]?.exportError" class="artifact-fail">
                      {{ artifactState[artifact.id]?.exportError }}
                    </span>
                  </div>
                </template>

                <template v-else-if="artifact.kind === 'templateHealth'">
                  <div class="artifact-head">
                    <v-icon icon="mdi-stethoscope" size="18" color="primary" />
                    <div class="artifact-title">{{ artifact.title }}</div>
                    <v-chip
                      size="x-small"
                      variant="tonal"
                      :color="artifact.data?.errorCount ? 'error' : 'success'"
                    >
                      {{ artifact.data?.errorCount ? $t('{count} 个错误', { count: artifact.data.errorCount }) : $t('通过') }}
                    </v-chip>
                  </div>
                  <div v-if="artifact.summary" class="artifact-summary">{{ artifact.summary }}</div>
                  <div class="text-caption rs-muted">
                    {{ $t('标签 {total} 个 · 有效 {resolved} 个 · 可自动修复 {fixable} 项', {
                      total: artifact.data?.tagCount ?? 0,
                      resolved: artifact.data?.resolvedCount ?? 0,
                      fixable: artifact.data?.fixableCount ?? 0,
                    }) }}
                  </div>
                  <div v-if="artifact.data?.issues?.length" class="health-issues">
                    <div
                      v-for="(issue, index) in artifact.data.issues"
                      :key="index"
                      class="health-issue"
                      :class="'health-' + (issue.severity || 'error')"
                    >
                      <div class="health-issue-head">
                        <v-chip size="x-small" variant="tonal" :color="issue.severity === 'warning' ? 'warning' : 'error'">
                          {{ issue.severity === 'warning' ? $t('提醒') : $t('错误') }}
                        </v-chip>
                        <code v-if="issue.raw">{{ issue.raw }}</code>
                        <span v-if="issue.location" class="rs-muted">· {{ issue.location }}</span>
                      </div>
                      <div class="health-issue-body">{{ issue.message }}</div>
                      <div v-if="issue.suggestedRaw" class="health-suggestion">
                        → <code>{{ issue.suggestedRaw }}</code>
                        <span v-if="issue.suggestionLabel" class="rs-muted"> {{ issue.suggestionLabel }}</span>
                      </div>
                    </div>
                  </div>
                  <div v-else class="text-caption rs-muted">{{ $t('模板中的占位符全部有效。') }}</div>
                  <details v-if="artifact.data?.warnings?.length" class="artifact-details">
                    <summary>{{ $t('查看扫描提示') }}</summary>
                    <pre>{{ artifact.data.warnings.join('\n') }}</pre>
                  </details>
                  <div class="artifact-actions">
                    <v-btn
                      v-if="artifact.data?.canAutoFix"
                      size="small"
                      color="primary"
                      variant="flat"
                      :loading="!!artifactState[artifact.id]?.busy"
                      :disabled="!!artifactState[artifact.id]?.ok"
                      @click="repairTemplate(artifact)"
                    >
                      {{ $t('修复并另存为模板') }}
                    </v-btn>
                    <span v-if="artifactState[artifact.id]?.ok" class="artifact-ok">
                      <v-icon icon="mdi-check-circle-outline" size="16" />
                      {{ artifactState[artifact.id]?.message }}
                      <router-link to="/templates">{{ $t('去模板列表') }}</router-link>
                    </span>
                    <span v-else-if="artifactState[artifact.id]?.ok === false" class="artifact-fail">
                      {{ artifactState[artifact.id]?.message }}
                    </span>
                  </div>
                </template>

                <template v-else-if="artifact.kind === 'reportReview'">
                  <div class="artifact-head">
                    <v-icon icon="mdi-chart-timeline-variant" size="18" color="primary" />
                    <div class="artifact-title">{{ artifact.title }}</div>
                  </div>
                  <div v-if="artifact.summary" class="artifact-summary">{{ artifact.summary }}</div>
                  <div v-if="artifact.data?.templates?.length" class="review-section">
                    <div class="review-section-title">{{ $t('模板检查') }}</div>
                    <div v-for="tpl in artifact.data.templates" :key="tpl.templateId" class="review-row">
                      <div class="review-row-head">
                        <span class="font-weight-medium">{{ tpl.name }}</span>
                        <v-chip
                          size="x-small"
                          variant="tonal"
                          :color="tpl.errorCount ? 'error' : tpl.warningCount ? 'warning' : 'success'"
                        >
                          {{ $t('{errors} 个错误 · {warnings} 个提醒', { errors: tpl.errorCount, warnings: tpl.warningCount }) }}
                        </v-chip>
                      </div>
                      <ul v-if="tpl.issues?.length" class="review-list">
                        <li v-for="(issue, index) in tpl.issues" :key="index">
                          {{ issue.message }} <code v-if="issue.raw">{{ issue.raw }}</code>
                        </li>
                      </ul>
                    </div>
                  </div>
                  <div v-if="artifact.data?.metrics?.length" class="review-section">
                    <div class="review-section-title">{{ $t('指标变化') }}</div>
                    <div v-for="metric in artifact.data.metrics" :key="metric.metricId" class="review-row">
                      <div class="review-row-head">
                        <span class="font-weight-medium">{{ metric.metricName }}</span>
                        <template v-if="metric.summary?.lastValue !== null && metric.summary?.lastValue !== undefined">
                          <span class="text-caption">{{ $t('最新 {value}', { value: formatReviewNumber(metric.summary.lastValue) }) }}</span>
                          <v-chip
                            v-if="metric.summary?.delta !== null && metric.summary?.delta !== undefined"
                            size="x-small"
                            variant="tonal"
                            :color="metric.summary.delta > 0 ? 'success' : metric.summary.delta < 0 ? 'error' : 'default'"
                          >
                            {{ formatReviewDelta(metric.summary.delta, metric.summary.deltaPct) }}
                          </v-chip>
                          <span v-if="metric.summary?.lastSnapshotName" class="text-caption rs-muted">
                            {{ metric.summary.lastSnapshotName }}
                          </span>
                        </template>
                        <span v-else class="text-caption rs-muted">{{ $t('暂无有效快照数据') }}</span>
                      </div>
                      <div v-if="metric.quality?.warnings?.length" class="review-note">
                        {{ metric.quality.warnings.join('；') }}
                      </div>
                    </div>
                  </div>
                  <div v-if="artifact.data?.alerts?.items?.length" class="review-section">
                    <div class="review-section-title">{{ $t('需关注告警') }}</div>
                    <div v-for="alert in artifact.data.alerts.items" :key="alert.id" class="review-row">
                      <div class="review-row-head">
                        <v-chip size="x-small" variant="tonal" :color="alert.severity === 'critical' ? 'error' : 'warning'">
                          {{ $t(alertStatusLabel(alert.status)) }}
                        </v-chip>
                        <span class="font-weight-medium">{{ alert.name }}</span>
                        <span v-if="alert.lastMessage" class="text-caption rs-muted">{{ alert.lastMessage }}</span>
                      </div>
                    </div>
                  </div>
                  <div v-if="artifact.data?.notes?.length" class="review-note">
                    {{ artifact.data.notes.join(' ') }}
                  </div>
                </template>

                <template v-else-if="artifact.kind === 'migrationReport'">
                  <div class="artifact-head">
                    <v-icon icon="mdi-file-swap-outline" size="18" color="primary" />
                    <div class="artifact-title">{{ artifact.title }}</div>
                    <v-chip size="x-small" variant="tonal" color="primary">
                      {{ (artifact.data?.templateFormat || artifact.data?.sourceType || '').toUpperCase() }}
                    </v-chip>
                  </div>
                  <div v-if="artifact.summary" class="artifact-summary">{{ artifact.summary }}</div>
                  <div class="text-caption rs-muted">
                    {{ artifact.data?.sourceName }}
                    <template v-if="artifact.data?.project"> · {{ artifact.data.project }}</template>
                  </div>
                  <div v-if="artifact.data?.mappings?.length" class="review-section">
                    <div class="review-section-title">{{ $t('占位符映射') }}</div>
                    <div v-for="(mapping, index) in artifact.data.mappings" :key="index" class="migration-mapping">
                      <code>{{ mapping.from }}</code>
                      <span class="rs-muted">→</span>
                      <code>{{ mapping.to }}</code>
                      <span v-if="mapping.targetName" class="text-caption rs-muted">{{ mapping.targetName }}</span>
                      <v-chip v-if="mapping.count > 1" size="x-small" variant="tonal">×{{ mapping.count }}</v-chip>
                    </div>
                  </div>
                  <div v-if="artifact.data?.issues?.length" class="review-section">
                    <div class="review-section-title">{{ $t('待确认问题') }}</div>
                    <div v-for="(issue, index) in artifact.data.issues" :key="index" class="migration-issue">
                      <v-chip size="x-small" variant="tonal" :color="issue.severity === 'error' ? 'error' : 'warning'">
                        {{ issue.severity === 'error' ? $t('错误') : $t('提醒') }}
                      </v-chip>
                      <span>{{ issue.message }}</span>
                      <code v-if="issue.token">{{ issue.token }}</code>
                    </div>
                  </div>
                  <div v-if="artifact.data?.notes?.length" class="review-section">
                    <div class="review-section-title">{{ $t('迁移说明') }}</div>
                    <ul class="review-list">
                      <li v-for="(note, index) in artifact.data.notes" :key="index">{{ note }}</li>
                    </ul>
                  </div>
                  <details v-if="artifact.data?.outlinePreview" class="artifact-details">
                    <summary>{{ $t('查看提取的文档结构') }}</summary>
                    <pre>{{ artifact.data.outlinePreview }}</pre>
                  </details>
                </template>
              </div>

              <div v-if="msg.truncated" class="agent-truncated text-caption">
                {{ $t('已达到最大工具调用轮数，结果可能不完整。') }}
              </div>
              <div v-if="msg.error" class="agent-error">{{ msg.error }}</div>
            </template>
          </div>
        </div>
      </div>

      <div class="agent-composer">
        <div v-if="pendingAttachment || attachError" class="agent-attachment-bar">
          <div v-if="pendingAttachment" class="agent-attachment-chip">
            <img
              v-if="pendingAttachment.previewUrl"
              :src="pendingAttachment.previewUrl"
              alt=""
              class="agent-attachment-thumb"
            />
            <v-icon
              v-else
              :icon="pendingAttachment.kind === 'document' ? 'mdi-file-document-outline' : 'mdi-image-outline'"
              size="16"
            />
            <span class="agent-attachment-name">{{ pendingAttachment.name }}</span>
            <v-btn
              icon="mdi-close"
              size="x-small"
              variant="text"
              :disabled="sending"
              :title="$t('移除附件')"
              :aria-label="$t('移除附件')"
              @click="clearAttachment"
            />
          </div>
          <span v-if="attachError" class="agent-attach-error">{{ attachError }}</span>
        </div>
        <div class="agent-composer-row">
          <v-textarea
            v-model="input"
            :placeholder="$t('例如：上周哪个站点不合格最多？请用查询验证。')"
            rows="1"
            auto-grow
            max-rows="6"
            variant="outlined"
            density="comfortable"
            hide-details
            :disabled="!canSend"
            @keydown.enter.exact.prevent="send()"
          />
          <v-btn
            icon="mdi-image-plus-outline"
            variant="text"
            :title="visionReady ? $t('附加参考图片（截图或 Figma 导出的 PNG），让 AI 按图片生成看板或迁移旧报告') : $t('未配置视觉模型，暂不能按图片生成看板或迁移旧报告')"
            :aria-label="$t('附加参考图片')"
            :disabled="!canSend || uploadingImage || uploadingDocument || !visionReady"
            :loading="uploadingImage"
            @click="pickImage"
          />
          <v-btn
            icon="mdi-paperclip"
            variant="text"
            :title="$t('附加旧报表/模板文件（DOCX / PPTX / XLSX / HTML），让 AI 生成迁移草稿')"
            :aria-label="$t('附加旧报表文件')"
            :disabled="!canSend || uploadingImage || uploadingDocument"
            :loading="uploadingDocument"
            @click="pickDocument"
          />
          <v-btn
            color="primary"
            variant="flat"
            prepend-icon="mdi-send-outline"
            :loading="sending"
            :disabled="!canSend || !input.trim() || uploadingImage || uploadingDocument"
            @click="send()"
          >
            {{ $t('发送') }}
          </v-btn>
        </div>
        <input
          ref="imageInput"
          type="file"
          accept="image/png,image/jpeg,image/webp"
          class="agent-file-input"
          @change="onImagePicked"
        />
        <input
          ref="docInput"
          type="file"
          accept=".docx,.pptx,.xlsx,.xlsm,.html,.htm"
          class="agent-file-input"
          @change="onDocumentPicked"
        />
      </div>
    </v-card>

    <div class="agent-footnote text-caption rs-muted">
      {{ $t('AI 可能会出错，请核对结果；助手会把完成任务所需的定义与数据预览发送给你配置的模型服务。') }}
    </div>

    <v-dialog v-model="skillsDialog" max-width="800" scrollable>
      <v-card>
        <v-card-title class="dialog-title-row">
          <span>{{ $t('AI 技能库（业务术语）') }}</span>
          <v-btn icon="mdi-close" variant="text" size="small" @click="skillsDialog = false" />
        </v-card-title>
        <v-card-text>
          <p class="text-body-2 rs-muted mb-3">
            {{ $t('把项目名称、业务口径、指标别名等写在技能里，助手每次回答都会自动参考，无需重复说明。') }}
          </p>
          <v-alert v-if="skillsError" type="error" variant="tonal" density="compact" class="mb-3">{{ skillsError }}</v-alert>
          <v-alert v-if="!skillsCanManage" type="info" variant="tonal" density="compact" class="mb-3">
            {{ $t('技能库由租户所有者或平台管理员维护，你可以查看当前生效的业务术语。') }}
          </v-alert>

          <div v-if="skillEditing" class="skill-form mb-4">
            <div class="text-subtitle-2 mb-2">{{ skillForm.id ? $t('编辑技能') : $t('新增技能') }}</div>
            <v-text-field
              v-model="skillForm.name"
              :label="$t('技能名称')"
              density="compact"
              variant="outlined"
              hide-details
              class="mb-2"
              :disabled="skillsSaving"
            />
            <v-select
              v-model="skillForm.project"
              :items="skillProjectOptions"
              :item-title="projectFilterTitle"
              :label="$t('适用范围')"
              density="compact"
              variant="outlined"
              hide-details
              class="mb-2"
              :disabled="skillsSaving"
            />
            <v-textarea
              v-model="skillForm.content"
              :label="$t('业务术语 / 口径说明')"
              :placeholder="$t('例如：抢修项目 = 抢修工单数据，重点看当日完工率与超时工单；「不合格」指检测结论为不合格的记录。')"
              rows="5"
              auto-grow
              variant="outlined"
              hide-details
              class="mb-2"
              :disabled="skillsSaving"
            />
            <div class="d-flex align-center ga-2">
              <v-switch
                v-model="skillForm.enabled"
                :label="$t('启用')"
                color="primary"
                density="compact"
                hide-details
                :disabled="skillsSaving"
              />
              <v-spacer />
              <v-btn variant="text" :disabled="skillsSaving" @click="cancelSkillEdit">{{ $t('取消') }}</v-btn>
              <v-btn color="primary" variant="flat" :loading="skillsSaving" @click="saveSkill">{{ $t('保存技能') }}</v-btn>
            </div>
          </div>

          <div v-if="skillsLoading" class="py-6 text-center">
            <v-progress-circular indeterminate color="primary" />
          </div>
          <div v-else-if="!skills.length" class="rs-empty py-6">
            <div class="rs-empty-title">{{ $t('还没有技能') }}</div>
            <div class="rs-empty-text">{{ $t('新增一个技能，把项目名称和业务术语告诉 AI 助手。') }}</div>
          </div>
          <div v-else class="skill-list">
            <div
              v-for="skill in skills"
              :key="skill.id"
              class="skill-item"
              :class="{ 'skill-item-disabled': !skill.enabled }"
            >
              <div class="skill-item-head">
                <v-icon
                  :icon="skill.enabled ? 'mdi-lightbulb-on-outline' : 'mdi-lightbulb-off-outline'"
                  size="18"
                  :color="skill.enabled ? 'primary' : undefined"
                />
                <div class="skill-item-name">{{ skill.name }}</div>
                <v-chip size="x-small" variant="tonal">{{ skill.project || $t('全部项目') }}</v-chip>
                <v-chip v-if="!skill.enabled" size="x-small" variant="tonal" color="warning">{{ $t('已停用') }}</v-chip>
                <v-spacer />
                <template v-if="skillsCanManage">
                  <v-btn
                    icon="mdi-pencil-outline"
                    variant="text"
                    size="small"
                    :disabled="skillsSaving"
                    @click="editSkill(skill)"
                  />
                  <v-btn
                    icon="mdi-delete-outline"
                    variant="text"
                    size="small"
                    color="error"
                    :disabled="skillsSaving"
                    @click="deleteSkill(skill)"
                  />
                </template>
              </div>
              <div class="skill-item-content">{{ skill.content }}</div>
            </div>
          </div>
        </v-card-text>
        <v-card-actions>
          <v-btn
            v-if="skillsCanManage && !skillEditing"
            variant="outlined"
            prepend-icon="mdi-plus"
            :disabled="skillsLoading || skillsSaving"
            @click="newSkill"
          >
            {{ $t('新增技能') }}
          </v-btn>
          <v-spacer />
          <v-btn variant="text" @click="skillsDialog = false">{{ $t('关闭') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <v-dialog v-model="inspectionsDialog" max-width="820" scrollable>
      <v-card>
        <v-card-title class="dialog-title-row">
          <span>{{ $t('工作区巡检') }}</span>
          <v-btn icon="mdi-close" variant="text" size="small" @click="inspectionsDialog = false" />
        </v-card-title>
        <v-card-text>
          <p class="text-body-2 rs-muted mb-3">
            {{ $t('后台会定期检查模板引用、告警、定时任务和指标快照；这里显示最近结果。巡检只给出建议，不会修改任何定义。') }}
          </p>
          <div class="d-flex align-center ga-2 mb-3">
            <v-btn
              size="small"
              color="primary"
              variant="flat"
              prepend-icon="mdi-play-outline"
              :loading="inspectionsRunning"
              :disabled="inspectionsLoading || inspectionsRunning"
              @click="runInspection"
            >
              {{ $t('立即巡检') }}
            </v-btn>
            <v-btn
              size="small"
              variant="text"
              prepend-icon="mdi-refresh"
              :disabled="inspectionsLoading || inspectionsRunning"
              @click="loadInspections"
            >
              {{ $t('刷新') }}
            </v-btn>
          </div>
          <v-alert v-if="inspectionsError" type="error" variant="tonal" density="compact" class="mb-3">
            {{ inspectionsError }}
          </v-alert>
          <div v-if="inspectionsLoading && !inspections.length" class="py-6 text-center">
            <v-progress-circular indeterminate color="primary" />
          </div>
          <div v-else-if="!inspections.length" class="rs-empty py-6">
            <div class="rs-empty-title">{{ $t('暂无巡检记录') }}</div>
            <div class="rs-empty-text">{{ $t('点击「立即巡检」运行一次，或等待后台定时巡检。') }}</div>
          </div>
          <div v-else class="inspection-list">
            <div v-for="report in inspections" :key="report.id" class="inspection-card">
              <div class="inspection-head">
                <div class="font-weight-medium">{{ formatInspectionTime(report.generatedAt) }}</div>
                <v-chip size="x-small" variant="tonal" :color="report.criticalCount ? 'error' : 'success'">
                  {{ $t('严重 {count}', { count: report.criticalCount || 0 }) }}
                </v-chip>
                <v-chip size="x-small" variant="tonal" :color="report.warningCount ? 'warning' : 'default'">
                  {{ $t('提醒 {count}', { count: report.warningCount || 0 }) }}
                </v-chip>
                <span class="text-caption rs-muted">{{ $t('{ms} ms', { ms: report.elapsedMs || 0 }) }}</span>
              </div>
              <div v-if="!report.findings?.length" class="text-caption rs-muted">
                {{ $t('本次巡检未发现问题。') }}
              </div>
              <div v-for="(finding, index) in report.findings || []" :key="index" class="inspection-finding">
                <div class="inspection-finding-head">
                  <v-chip
                    size="x-small"
                    variant="tonal"
                    :color="finding.severity === 'critical' ? 'error' : finding.severity === 'warning' ? 'warning' : 'default'"
                  >
                    {{ $t(inspectionCategoryLabel(finding.category)) }}
                  </v-chip>
                  <span class="font-weight-medium">{{ finding.title }}</span>
                  <router-link v-if="finding.link" :to="finding.link" class="text-caption" @click="inspectionsDialog = false">
                    {{ $t('去查看') }}
                  </router-link>
                </div>
                <div v-if="finding.detail" class="inspection-finding-detail">{{ finding.detail }}</div>
                <ul v-if="finding.items?.length" class="review-list">
                  <li v-for="(line, lineIndex) in finding.items" :key="lineIndex">{{ line }}</li>
                </ul>
              </div>
            </div>
          </div>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="inspectionsDialog = false">{{ $t('关闭') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, nextTick, onMounted, reactive, ref } from 'vue'
import { useRoute } from 'vue-router'
import { apiFetch } from '../lib/api'
import { renderMarkdown } from '../lib/markdown'
import { ALL_PROJECTS, projectFilterTitle, useProjectFilter } from '../lib/projectFilter'
import { locale, t } from '../i18n'

type AgentStatus = {
  enabled: boolean
  configured: boolean
  model?: string
  baseUrl?: string
  maxSteps?: number
  apiKeyConfigured?: boolean
  maxStoredTurns?: number
  historyEnabled?: boolean
  outputSql?: boolean
  visionConfigured?: boolean
  visionModel?: string
  visionMaxImageBytes?: number
}

type ChatAttachment = {
  name: string
  uploadId?: string
  previewUrl?: string
  kind?: 'image' | 'document'
}

type AgentStep = {
  name: string
  title?: string
  status?: string
  summary?: string
  arguments?: any
  result?: any
}

type AgentArtifact = {
  id: string
  kind: string
  title?: string
  summary?: string
  data?: any
}

type WorkflowPlanStep = {
  title: string
  toolHint?: string
  acceptance?: string
}

type WorkflowPlan = {
  goal?: string
  steps?: WorkflowPlanStep[]
  risks?: string[]
}

type WorkflowReview = {
  verdict?: string
  issues?: string[]
  revisionInstructions?: string
  error?: string
}

type WorkflowPhase = {
  name: string
  status?: string
  summary?: string
  elapsedMs?: number
}

type WorkflowTrace = {
  plan?: WorkflowPlan
  review?: WorkflowReview
  iterations?: number
  phases?: WorkflowPhase[]
}

type AgentTurnResponse = {
  reply: string
  steps?: AgentStep[]
  artifacts?: AgentArtifact[]
  model?: string
  sessionId?: string
  truncated?: boolean
  elapsedMs?: number
  plan?: WorkflowPlan
  review?: WorkflowReview
  iterations?: number
  phases?: WorkflowPhase[]
}

type ChatMessage = {
  id: number
  role: 'user' | 'assistant'
  content: string
  attachments?: ChatAttachment[]
  steps?: AgentStep[]
  artifacts?: AgentArtifact[]
  workflow?: WorkflowTrace
  pending?: boolean
  error?: string
  truncated?: boolean
}

type AgentHistoryMessage = {
  role: 'user' | 'assistant'
  content: string
  steps?: AgentStep[]
  artifacts?: AgentArtifact[]
  workflow?: WorkflowTrace
  truncated?: boolean
}

type AgentHistoryResponse = {
  enabled?: boolean
  maxStoredTurns?: number
  sessionId?: string
  updatedAt?: string
  messages?: AgentHistoryMessage[]
}

type ArtifactState = {
  busy?: boolean
  ok?: boolean
  message?: string
  link?: string
  exporting?: 'xlsx' | 'csv' | ''
  exportError?: string
}

type AgentSkill = {
  id: string
  name: string
  project?: string
  content: string
  enabled: boolean
  createdAt?: string
  updatedAt?: string
}

type AgentSkillsResponse = {
  items?: AgentSkill[]
  canManage?: boolean
}

const route = useRoute()
const { projectFilter, projectOptions, setProjectNames, onProjectChange } = useProjectFilter()
const skillProjectOptions = computed(() => [ALL_PROJECTS, ...projectOptions.value.slice(1)])

const skillsDialog = ref(false)
const skillsLoading = ref(false)
const skillsSaving = ref(false)
const skillsError = ref('')
const skills = ref<AgentSkill[]>([])
const skillsCanManage = ref(false)
const skillEditing = ref(false)
const skillForm = reactive({
  id: '',
  name: '',
  project: ALL_PROJECTS as string,
  content: '',
  enabled: true,
})

const SHOW_SQL_STORAGE_KEY = 'rs-agent-show-sql'

function readStoredShowSql() {
  try {
    return localStorage.getItem(SHOW_SQL_STORAGE_KEY) !== '0'
  } catch {
    return true
  }
}

const WORKFLOW_STORAGE_KEY = 'rs-agent-workflow-mode'

function readStoredWorkflow() {
  try {
    return localStorage.getItem(WORKFLOW_STORAGE_KEY) === '1'
  } catch {
    return false
  }
}

const status = ref<AgentStatus | null>(null)
const workflowMode = ref(readStoredWorkflow())
const showSql = ref(readStoredShowSql())
const sqlOutputAllowed = computed(() => status.value?.outputSql !== false)
const showSqlActive = computed(() => sqlOutputAllowed.value && showSql.value)

function persistShowSql() {
  try {
    localStorage.setItem(SHOW_SQL_STORAGE_KEY, showSql.value ? '1' : '0')
  } catch {
    /* storage may be unavailable */
  }
}

function persistWorkflowMode() {
  try {
    localStorage.setItem(WORKFLOW_STORAGE_KEY, workflowMode.value ? '1' : '0')
  } catch {
    /* storage may be unavailable */
  }
}

const statusError = ref('')
const historyError = ref('')
const historyLoading = ref(true)
const maxStoredTurns = ref(20)
const messages = ref<ChatMessage[]>([])
const input = ref('')
const sending = ref(false)
const scrollEl = ref<HTMLElement | null>(null)
const imageInput = ref<HTMLInputElement | null>(null)
const docInput = ref<HTMLInputElement | null>(null)
const uploadingImage = ref(false)
const uploadingDocument = ref(false)
const pendingAttachment = ref<ChatAttachment | null>(null)
const attachError = ref('')
const visionReady = computed(() => !!status.value?.visionConfigured)
const artifactState = reactive<Record<string, ArtifactState>>({})
const inspectionsDialog = ref(false)
const inspectionsLoading = ref(false)
const inspectionsRunning = ref(false)
const inspectionsError = ref('')
const inspections = ref<any[]>([])
let nextMessageId = 1

/// Stable per-conversation id sent as the provider's session header (e.g. x-opencode-session).
/// It is regenerated when the conversation is cleared.
function newSessionId() {
  const bytes = new Uint8Array(16)
  if (typeof crypto !== 'undefined' && typeof crypto.getRandomValues === 'function') {
    crypto.getRandomValues(bytes)
  } else {
    for (let i = 0; i < bytes.length; i++) bytes[i] = Math.floor(Math.random() * 256)
  }
  return 'ses_' + Array.from(bytes, (byte) => byte.toString(16).padStart(2, '0')).join('')
}
const sessionId = ref(newSessionId())

const suggestions = [
  {
    icon: 'mdi-database-search-outline',
    title: '分析我的工作区，推荐适合的指标和图表',
    prompt: '请先查看我的工作区和现有数据源，推荐 3 个适合建模或可视化的分析方向，并说明理由。',
  },
  {
    icon: 'mdi-pencil-ruler-outline',
    title: '用自然语言建模：按站点统计不合格数',
    prompt: '请查看我的数据源，设计一个按站点统计不合格数量的指标或表格；先验证，再给出可保存的草稿。',
  },
  {
    icon: 'mdi-chart-line',
    title: '解读最近的指标变化并给出图表建议',
    prompt: '请查看现有度量值和数据源，找出可以对比时间变化或分类差异的指标，解释可能的变化原因，并给出图表建议。',
  },
  {
    icon: 'mdi-table-search',
    title: '临时取数：上周哪个站点不合格最多？',
    prompt: '上周哪个站点不合格最多？请用查询验证，并说明时间范围和依据。',
  },
  {
    icon: 'mdi-file-word-outline',
    title: '生成一个 HTML 报告模板初稿',
    prompt: '请根据我工作区现有的指标和表格，生成一个结构清晰、可直接使用的 HTML 月度报告模板初稿。',
  },
  {
    icon: 'mdi-file-document-edit-outline',
    title: '生成一个 DOCX 报告模板初稿',
    prompt: '请根据我工作区现有的指标和表格，生成一个结构清晰、可直接使用的 DOCX 月度报告模板初稿。',
  },
  {
    icon: 'mdi-stethoscope',
    title: '模板体检：检查失效占位符并给出修复建议',
    prompt: '请对当前项目的模板做一次模板体检，列出失效的标签、位置和修复建议；如果有可自动修复的，请生成修复卡片。',
  },
  {
    icon: 'mdi-chart-timeline-variant',
    title: '报告自动点评：指标变化、风险与建议',
    prompt: '请对当前项目最近一期报告做自动点评：结合模板检查、指标快照变化和告警状态，给出结论、证据、风险与建议。',
  },
  {
    icon: 'mdi-bell-alert-outline',
    title: '告警分诊：哪些告警需要先处理？',
    prompt: '请对当前项目的告警做分诊摘要，按优先级列出需要处理的告警、依据和建议动作。',
  },
  {
    icon: 'mdi-shield-search',
    title: '敏感字段扫描与行级安全建议',
    prompt: '请扫描当前项目数据源中的敏感字段，说明风险等级并给出脱敏或行级安全建议；不要直接修改定义。',
  },
  {
    icon: 'mdi-calendar-clock-outline',
    title: '用自然语言配置定时任务与告警',
    prompt: '请帮我为当前项目的报告配置一个每周一 09:00 发送的定时任务，并为关键指标配置阈值告警；先查看现有模板和指标，再给出可保存的草稿。',
  },
  {
    icon: 'mdi-package-variant-closed',
    title: '一句话生成完整报告包',
    prompt: '请用一句话生成一个完整的月度经营报告包：先查看当前项目的数据源和指标，再生成指标、表格、HTML 模板、定时发送和告警的可保存草稿。',
  },
  {
    icon: 'mdi-file-swap-outline',
    title: '迁移旧报表或旧模板（DOCX / PPTX / XLSX / HTML / 截图）',
    prompt: '我想迁移旧报表或旧模板。请先说明可以上传哪些文件格式、会生成哪些可保存草稿，以及打开右上角「深度模式」有什么帮助。',
  },
]

const canSend = computed(
  () => !!status.value?.enabled && !!status.value?.configured && !sending.value && !historyLoading.value,
)

const definitionEndpoints: Record<string, string> = {
  metric: '/api/metrics',
  table: '/api/tables',
  datasource: '/api/datasources',
  dashboard: '/api/dashboards',
  schedule: '/api/schedules',
  alert: '/api/alerts',
}

const definitionLinks: Record<string, string> = {
  metric: '/metrics',
  table: '/tables',
  datasource: '/datasources',
  dashboard: '/dashboards',
  schedule: '/schedules',
  alert: '/alerts',
}

function definitionKindLabel(kind?: string) {
  if (kind === 'metric') return '度量值'
  if (kind === 'table') return '表格'
  if (kind === 'datasource') return '数据源'
  if (kind === 'dashboard') return '看板'
  if (kind === 'schedule') return '定时任务'
  if (kind === 'alert') return '告警'
  return kind || ''
}

/// Wireframe preview of a dashboard definition draft: the start canvas with every card at its
/// saved x/y/w/h, so a layout proposal (or an AI arrangement) can be checked before saving.
function draftLayoutStartCanvas(definition: any) {
  const canvases = Array.isArray(definition?.canvases) ? definition.canvases : []
  return canvases.find((canvas: any) => canvas?.isStart) || canvases[0] || null
}

function draftLayoutSize(definition: any) {
  return {
    w: Math.max(120, Number(definition?.width) || 1280),
    h: Math.max(90, Number(definition?.height) || 800),
  }
}

function draftLayoutViewBox(definition: any) {
  const size = draftLayoutSize(definition)
  return `0 0 ${size.w} ${size.h}`
}

function draftLayoutCards(definition: any) {
  const canvas = draftLayoutStartCanvas(definition)
  const cards = Array.isArray(canvas?.cards) ? canvas.cards : []
  return cards
    .filter((card: any) => card && typeof card === 'object')
    .map((card: any) => {
      const x = Number(card.x) || 0
      const y = Number(card.y) || 0
      const w = Math.max(0, Number(card.w) || 0)
      const h = Math.max(0, Number(card.h) || 0)
      const full = String(card.title || card.type || card.id || '')
      return {
        id: String(card.id || `${x}:${y}:${w}:${h}`),
        x,
        y,
        w,
        h,
        full,
        label: full.length > 14 ? `${full.slice(0, 13)}…` : full,
      }
    })
}

function pretty(value: any) {
  if (value === undefined || value === null) return ''
  try {
    return JSON.stringify(value, null, 2)
  } catch {
    return String(value)
  }
}

function redactSql(value: any): any {
  if (Array.isArray(value)) return value.map(redactSql)
  if (value && typeof value === 'object') {
    const copy: Record<string, any> = {}
    for (const [key, item] of Object.entries(value)) {
      if (key.toLowerCase() === 'sql') continue
      copy[key] = redactSql(item)
    }
    return copy
  }
  return value
}

function prettyStep(value: any) {
  return pretty(showSqlActive.value ? value : redactSql(value))
}

function displayValue(value: any) {
  if (value === null || value === undefined) return '—'
  if (typeof value === 'object') {
    try {
      return JSON.stringify(value)
    } catch {
      return String(value)
    }
  }
  return String(value)
}

function setArtifact(id: string, patch: ArtifactState) {
  artifactState[id] = { ...(artifactState[id] || {}), ...patch }
}

function base64ToBytes(value: string): Uint8Array {
  const binary = atob(value)
  const bytes = new Uint8Array(binary.length)
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i)
  return bytes
}

async function loadProjects() {
  try {
    const projects = await apiFetch<any[]>('/api/projects')
    setProjectNames((projects || []).map((project: any) => project?.name ?? project))
  } catch {
    /* the project list is optional context for the assistant */
  }
}

function openSkills() {
  skillsDialog.value = true
  void loadSkills()
}

async function loadSkills() {
  skillsLoading.value = true
  skillsError.value = ''
  try {
    const response = await apiFetch<AgentSkillsResponse>('/api/agent/skills')
    skills.value = Array.isArray(response?.items) ? response.items : []
    skillsCanManage.value = !!response?.canManage
  } catch (e: any) {
    skillsError.value = e?.message || t('加载技能库失败')
  } finally {
    skillsLoading.value = false
  }
}

function resetSkillForm() {
  Object.assign(skillForm, {
    id: '',
    name: '',
    project: projectFilter.value !== ALL_PROJECTS ? projectFilter.value : ALL_PROJECTS,
    content: '',
    enabled: true,
  })
}

function newSkill() {
  resetSkillForm()
  skillEditing.value = true
  skillsError.value = ''
}

function editSkill(skill: AgentSkill) {
  Object.assign(skillForm, {
    id: skill.id,
    name: skill.name || '',
    project: skill.project || ALL_PROJECTS,
    content: skill.content || '',
    enabled: skill.enabled !== false,
  })
  skillEditing.value = true
  skillsError.value = ''
}

function cancelSkillEdit() {
  skillEditing.value = false
  Object.assign(skillForm, { id: '', name: '', project: ALL_PROJECTS, content: '', enabled: true })
}

async function saveSkill() {
  const name = skillForm.name.trim()
  const content = skillForm.content.trim()
  if (!name || !content) {
    skillsError.value = t('请填写技能名称和业务术语说明')
    return
  }
  skillsSaving.value = true
  skillsError.value = ''
  try {
    await apiFetch('/api/agent/skills', {
      method: 'POST',
      body: JSON.stringify({
        id: skillForm.id || undefined,
        name,
        project: skillForm.project === ALL_PROJECTS ? '' : skillForm.project,
        content,
        enabled: skillForm.enabled,
      }),
    })
    cancelSkillEdit()
    await loadSkills()
  } catch (e: any) {
    skillsError.value = e?.message || t('保存技能失败')
  } finally {
    skillsSaving.value = false
  }
}

async function deleteSkill(skill: AgentSkill) {
  if (!confirm(t('删除技能「{name}」？', { name: skill.name }))) return
  skillsSaving.value = true
  skillsError.value = ''
  try {
    await apiFetch(`/api/agent/skills/${encodeURIComponent(skill.id)}`, { method: 'DELETE' })
    if (skillForm.id === skill.id) cancelSkillEdit()
    await loadSkills()
  } catch (e: any) {
    skillsError.value = e?.message || t('删除技能失败')
  } finally {
    skillsSaving.value = false
  }
}

async function loadStatus() {
  try {
    status.value = await apiFetch<AgentStatus>('/api/agent/status')
    if (typeof status.value?.maxStoredTurns === 'number') maxStoredTurns.value = status.value.maxStoredTurns
  } catch (e: any) {
    statusError.value = e?.message || t('加载失败')
  }
}

async function loadHistory() {
  historyLoading.value = true
  historyError.value = ''
  try {
    const history = await apiFetch<AgentHistoryResponse>('/api/agent/history')
    if (typeof history.maxStoredTurns === 'number') maxStoredTurns.value = history.maxStoredTurns
    if (Array.isArray(history.messages)) {
      messages.value = history.messages
        .filter((message) => message && (message.role === 'user' || message.role === 'assistant'))
        .map((message) => ({
          id: nextMessageId++,
          role: message.role as 'user' | 'assistant',
          content: message.content || '',
          steps: message.steps || [],
          artifacts: message.artifacts || [],
          workflow: message.workflow,
          truncated: !!message.truncated,
        }))
    }
    if (history.sessionId) sessionId.value = history.sessionId
  } catch (e: any) {
    historyError.value = e?.message || t('加载对话历史失败')
  } finally {
    historyLoading.value = false
  }
}

async function scrollToBottom() {
  await nextTick()
  const element = scrollEl.value
  if (element) element.scrollTop = element.scrollHeight
}

async function clearChat() {
  if (sending.value || historyLoading.value) return
  try {
    await apiFetch('/api/agent/history', { method: 'DELETE' })
  } catch (e: any) {
    historyError.value = e?.message || t('清空对话失败')
    return
  }
  historyError.value = ''
  messages.value = []
  sessionId.value = newSessionId()
  attachError.value = ''
  clearAttachment()
  for (const key of Object.keys(artifactState)) delete artifactState[key]
}

// ---------------------------------------------------------------- reference image attachment

const IMAGE_TYPES = ['image/png', 'image/jpeg', 'image/webp']
const IMAGE_MAX_BYTES = 8 * 1024 * 1024

function pickImage() {
  if (!visionReady.value || uploadingImage.value || sending.value) return
  attachError.value = ''
  imageInput.value?.click()
}

function clearAttachment() {
  if (pendingAttachment.value?.previewUrl) URL.revokeObjectURL(pendingAttachment.value.previewUrl)
  pendingAttachment.value = null
}

/// Uploads the reference image to the short-lived tenant temp store and remembers its upload id
/// for the next chat turn. Nothing is written into a dashboard until the user saves the draft.
async function onImagePicked(event: Event) {
  const inputEl = event.target as HTMLInputElement
  const file = inputEl.files?.[0]
  inputEl.value = ''
  if (!file) return
  attachError.value = ''
  if (!IMAGE_TYPES.includes(file.type)) {
    attachError.value = t('支持 PNG / JPG / WEBP 图片')
    return
  }
  const configuredMax = Number(status.value?.visionMaxImageBytes)
  const maxBytes = Number.isFinite(configuredMax) && configuredMax > 0 ? configuredMax : IMAGE_MAX_BYTES
  if (file.size > maxBytes) {
    attachError.value = t('图片过大（最大 {mb} MB）', { mb: Math.round(maxBytes / 1024 / 1024) })
    return
  }
  uploadingImage.value = true
  const previewUrl = URL.createObjectURL(file)
  try {
    const form = new FormData()
    form.append('file', file)
    const response = await fetch('/api/agent/uploads', {
      method: 'POST',
      body: form,
      credentials: 'include',
      headers: { 'Accept-Language': locale.value },
    })
    let payload: any = null
    try {
      const raw = await response.text()
      payload = raw ? JSON.parse(raw) : null
    } catch {
      payload = null
    }
    if (!response.ok) throw new Error(payload?.error || t('图片上传失败'))
    clearAttachment()
    pendingAttachment.value = {
      name: String(payload?.name || file.name || 'image'),
      uploadId: String(payload?.uploadId || ''),
      previewUrl,
      kind: 'image',
    }
    if (!input.value.trim()) {
      input.value = t('请参考这张图片设计一个看板，布局和风格尽量接近，并绑定到工作区的指标和表格。')
    }
  } catch (e: any) {
    URL.revokeObjectURL(previewUrl)
    attachError.value = e?.message || t('图片上传失败')
  } finally {
    uploadingImage.value = false
  }
}

const DOCUMENT_EXTENSIONS = ['.docx', '.pptx', '.xlsx', '.xlsm', '.html', '.htm']
const DOCUMENT_MAX_BYTES = 25 * 1024 * 1024

function pickDocument() {
  if (uploadingDocument.value || uploadingImage.value || sending.value) return
  attachError.value = ''
  docInput.value?.click()
}

/// Uploads a legacy report/template document to the short-lived tenant temp store. Only the
/// upload id travels with the next turn; migration creates drafts that still need confirmation.
async function onDocumentPicked(event: Event) {
  const inputEl = event.target as HTMLInputElement
  const file = inputEl.files?.[0]
  inputEl.value = ''
  if (!file) return
  attachError.value = ''
  const lower = file.name.toLowerCase()
  if (!DOCUMENT_EXTENSIONS.some((extension) => lower.endsWith(extension))) {
    attachError.value = t('支持 DOCX / PPTX / XLSX / HTML 旧报表或模板文件')
    return
  }
  if (file.size > DOCUMENT_MAX_BYTES) {
    attachError.value = t('文件过大（最大 {mb} MB）', { mb: Math.round(DOCUMENT_MAX_BYTES / 1024 / 1024) })
    return
  }
  uploadingDocument.value = true
  try {
    const form = new FormData()
    form.append('file', file)
    const response = await fetch('/api/agent/uploads', {
      method: 'POST',
      body: form,
      credentials: 'include',
      headers: { 'Accept-Language': locale.value },
    })
    let payload: any = null
    try {
      const raw = await response.text()
      payload = raw ? JSON.parse(raw) : null
    } catch {
      payload = null
    }
    if (!response.ok) throw new Error(payload?.error || t('文件上传失败'))
    clearAttachment()
    pendingAttachment.value = {
      name: String(payload?.name || file.name || 'document'),
      uploadId: String(payload?.uploadId || ''),
      kind: 'document',
    }
    if (!input.value.trim()) {
      input.value = t('请分析这个旧报表/模板文件，生成迁移草稿，并说明占位符映射和需要确认的问题。')
    }
  } catch (e: any) {
    attachError.value = e?.message || t('文件上传失败')
  } finally {
    uploadingDocument.value = false
  }
}

async function send(preset?: string) {
  const text = (preset ?? input.value).trim()
  if (!text || sending.value || uploadingImage.value || uploadingDocument.value || !canSend.value) return

  const history = messages.value
    .filter((message) => message.role === 'user' || (message.role === 'assistant' && !!message.content && !message.pending && !message.error))
    .map((message) => ({ role: message.role, content: message.content }))
    .slice(-12)

  const attachment = pendingAttachment.value
  const attachments = attachment?.uploadId
    ? [{ uploadId: attachment.uploadId, name: attachment.name }]
    : undefined
  messages.value.push({
    id: nextMessageId++,
    role: 'user',
    content: text,
    attachments: attachment ? [{ name: attachment.name, kind: attachment.kind || 'image' }] : undefined,
  })
  input.value = ''
  if (attachment) clearAttachment()
  attachError.value = ''
  messages.value.push({ id: nextMessageId++, role: 'assistant', content: '', steps: [], artifacts: [], pending: true })
  const assistantIndex = messages.value.length - 1
  sending.value = true
  await scrollToBottom()

  try {
    const endpoint = workflowMode.value ? '/api/agent/workflows' : '/api/agent/chat'
    const response = await apiFetch<AgentTurnResponse>(endpoint, {
      method: 'POST',
      body: JSON.stringify({
        prompt: text,
        history,
        sessionId: sessionId.value,
        project: projectFilter.value !== ALL_PROJECTS ? projectFilter.value : undefined,
        attachments,
      }),
    })
    if (response.sessionId) sessionId.value = response.sessionId
    const workflow: WorkflowTrace | undefined = response.plan
      ? {
          plan: response.plan,
          review: response.review,
          iterations: response.iterations,
          phases: response.phases,
        }
      : undefined
    messages.value[assistantIndex] = {
      ...messages.value[assistantIndex],
      pending: false,
      content: response.reply || '',
      steps: response.steps || [],
      artifacts: response.artifacts || [],
      workflow,
      truncated: !!response.truncated,
    }
    // Mirror the server-side history cap so the transcript shown now matches what is reloaded.
    if (maxStoredTurns.value > 0) {
      const limit = maxStoredTurns.value * 2
      if (messages.value.length > limit) messages.value = messages.value.slice(messages.value.length - limit)
    }
    historyError.value = ''
  } catch (e: any) {
    messages.value[assistantIndex] = {
      ...messages.value[assistantIndex],
      pending: false,
      error: e?.message || t('请求失败，请稍后重试。'),
    }
  } finally {
    sending.value = false
    await scrollToBottom()
  }
}

/// Explicitly discards an unsaved draft card (no server-side side effect; nothing was saved).
function cancelArtifact(message: ChatMessage, artifact: AgentArtifact) {
  if (artifactState[artifact.id]?.busy) return
  if (Array.isArray(message.artifacts)) {
    message.artifacts = message.artifacts.filter((item) => item.id !== artifact.id)
  }
  delete artifactState[artifact.id]
}

async function saveDefinition(artifact: AgentArtifact) {
  const kind = artifact.data?.definitionKind
  const endpoint = definitionEndpoints[kind]
  if (!endpoint || !artifact.data?.definition) return
  setArtifact(artifact.id, { busy: true, message: '' })
  try {
    await apiFetch(endpoint, { method: 'POST', body: JSON.stringify(artifact.data.definition) })
    setArtifact(artifact.id, {
      busy: false,
      ok: true,
      message: t('已保存'),
      link: definitionLinks[kind] || '/',
    })
  } catch (e: any) {
    setArtifact(artifact.id, { busy: false, ok: false, message: e?.message || t('保存失败') })
  }
}

async function exportDataResult(artifact: AgentArtifact, format: 'xlsx' | 'csv') {
  const data = artifact.data
  if (!data?.columns?.length || artifactState[artifact.id]?.exporting) return
  setArtifact(artifact.id, { exporting: format, exportError: '' })
  try {
    const fileName = artifact.title || t('查询结果')
    const res = await fetch('/api/agent/export', {
      method: 'POST',
      credentials: 'include',
      headers: { 'Content-Type': 'application/json', 'Accept-Language': locale.value },
      body: JSON.stringify({ format, fileName, data }),
    })
    if (!res.ok) {
      let message = t('导出失败: {status}', { status: res.status })
      try {
        const payload = await res.json()
        if (payload?.error) message = payload.error
      } catch {
        // keep the status message
      }
      throw new Error(message)
    }
    const disposition = res.headers.get('Content-Disposition') || ''
    const match = /filename\*=UTF-8''([^;]+)/i.exec(disposition) || /filename="?([^";]+)"?/i.exec(disposition)
    const name = match ? decodeURIComponent(match[1]) : `${fileName}.${format}`
    const blob = await res.blob()
    const href = URL.createObjectURL(blob)
    const link = document.createElement('a')
    link.href = href
    link.download = name
    document.body.appendChild(link)
    link.click()
    link.remove()
    setTimeout(() => URL.revokeObjectURL(href), 1000)
    setArtifact(artifact.id, { exporting: '', exportError: '' })
  } catch (e: any) {
    setArtifact(artifact.id, { exporting: '', exportError: e?.message || t('导出失败') })
  }
}

function downloadTemplateDraft(artifact: AgentArtifact) {
  const data = artifact.data || {}
  const format = data.format || 'html'
  let blob: Blob
  if (format === 'html') {
    blob = new Blob([data.content || ''], { type: 'text/html;charset=utf-8' })
  } else if (format === 'pptx') {
    blob = new Blob([base64ToBytes(data.base64 || '')], {
      type: 'application/vnd.openxmlformats-officedocument.presentationml.presentation',
    })
  } else {
    blob = new Blob([base64ToBytes(data.base64 || '')], {
      type: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
    })
  }
  const url = URL.createObjectURL(blob)
  const link = document.createElement('a')
  link.href = url
  link.download = data.fileName || `draft.${format}`
  document.body.appendChild(link)
  link.click()
  link.remove()
  URL.revokeObjectURL(url)
}

async function saveTemplateDraft(artifact: AgentArtifact) {
  const data = artifact.data || {}
  const format = data.format || 'html'
  setArtifact(artifact.id, { busy: true, message: '' })
  try {
    const bytes =
      format === 'html'
        ? new TextEncoder().encode(data.content || '')
        : base64ToBytes(data.base64 || '')
    const mime =
      format === 'html'
        ? 'text/html;charset=utf-8'
        : format === 'pptx'
          ? 'application/vnd.openxmlformats-officedocument.presentationml.presentation'
          : 'application/vnd.openxmlformats-officedocument.wordprocessingml.document'
    const file = new File([bytes], data.fileName || `draft.${format}`, { type: mime })
    const form = new FormData()
    form.append('file', file)
    form.append('name', artifact.title || data.fileName || 'template-draft')
    form.append('project', data.project || '默认项目')
    const response = await fetch('/api/templates/upload', {
      method: 'POST',
      body: form,
      credentials: 'include',
      headers: { 'Accept-Language': locale.value },
    })
    let payload: any = null
    try {
      const text = await response.text()
      payload = text ? JSON.parse(text) : null
    } catch {
      payload = null
    }
    if (!response.ok) throw new Error(payload?.error || payload?.message || t('保存失败'))
    setArtifact(artifact.id, { busy: false, ok: true, message: t('已保存为模板'), link: '/templates' })
  } catch (e: any) {
    setArtifact(artifact.id, { busy: false, ok: false, message: e?.message || t('保存失败') })
  }
}

async function repairTemplate(artifact: AgentArtifact) {
  const templateId = artifact.data?.templateId
  if (!templateId) return
  setArtifact(artifact.id, { busy: true, message: '' })
  try {
    const result = await apiFetch<any>(`/api/templates/${encodeURIComponent(templateId)}/repair`, { method: 'POST' })
    const name = result?.newTemplate?.name || ''
    setArtifact(artifact.id, {
      busy: false,
      ok: true,
      message: t('已修复并另存为新模板「{name}」', { name }),
      link: '/templates',
    })
  } catch (e: any) {
    setArtifact(artifact.id, { busy: false, ok: false, message: e?.message || t('修复失败') })
  }
}

function workflowVerdictLabel(verdict?: string) {
  if (verdict === 'revise') return '需修订'
  return '通过'
}

function workflowPhaseLabel(name?: string) {
  if (name === 'planner') return '规划'
  if (name === 'executor') return '执行'
  if (name === 'executor_revision') return '修订执行'
  if (name === 'reviewer') return '复核'
  if (name === 'reviewer_final') return '最终复核'
  return name || ''
}

function formatReviewNumber(value: any) {
  const number = Number(value)
  if (!Number.isFinite(number)) return String(value ?? '')
  return number.toLocaleString(undefined, { maximumFractionDigits: 2 })
}

function formatReviewDelta(delta: any, pct: any) {
  const change = Number(delta)
  const percent = Number(pct)
  const sign = change > 0 ? '+' : ''
  if (Number.isFinite(percent)) return `${sign}${percent.toFixed(1)}%`
  return Number.isFinite(change) ? `${sign}${formatReviewNumber(change)}` : '—'
}

function alertStatusLabel(status?: string) {
  if (status === 'firing') return '触发'
  if (status === 'failed') return '失败'
  if (status === 'never') return '未运行'
  if (status === 'ok') return '正常'
  return status || ''
}

function inspectionCategoryLabel(category?: string) {
  if (category === 'template') return '模板'
  if (category === 'alert') return '告警'
  if (category === 'schedule') return '定时任务'
  if (category === 'metricSnapshot') return '指标快照'
  return category || ''
}

function formatInspectionTime(value?: string) {
  if (!value) return ''
  const date = new Date(value)
  return Number.isNaN(date.getTime()) ? String(value) : date.toLocaleString()
}

async function openInspections() {
  inspectionsDialog.value = true
  await loadInspections()
}

async function loadInspections() {
  inspectionsLoading.value = true
  inspectionsError.value = ''
  try {
    const response = await apiFetch<{ items?: any[] }>('/api/agent/inspections?limit=10')
    inspections.value = response.items || []
  } catch (e: any) {
    inspectionsError.value = e?.message || t('加载巡检报告失败')
  } finally {
    inspectionsLoading.value = false
  }
}

async function runInspection() {
  if (inspectionsRunning.value) return
  inspectionsRunning.value = true
  inspectionsError.value = ''
  try {
    await apiFetch('/api/agent/inspections/run', { method: 'POST' })
    await loadInspections()
  } catch (e: any) {
    inspectionsError.value = e?.message || t('巡检失败')
  } finally {
    inspectionsRunning.value = false
  }
}

onMounted(async () => {
  await Promise.all([loadStatus(), loadHistory(), loadProjects()])
  // A link from 指标快照 pre-fills the composer (never auto-sends, so no tokens are spent by surprise).
  const prompt = String(route.query.prompt || '').trim()
  if (prompt && !input.value) input.value = prompt
  await scrollToBottom()
})
</script>

<style scoped>
.agent-card {
  display: flex;
  flex-direction: column;
  overflow: hidden;
}

.agent-scroll {
  min-height: 430px;
  max-height: calc(100vh - 330px);
  overflow-y: auto;
  padding: 20px;
  background: var(--rs-bg-light);
}

.agent-history-loading {
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 9px;
  min-height: 180px;
  color: var(--rs-text-secondary);
  font-size: 0.88rem;
}

.agent-welcome {
  display: flex;
  flex-direction: column;
  align-items: center;
  text-align: center;
  padding: 22px 12px 8px;
}

.agent-welcome-title {
  margin: 10px 0 4px;
  font-size: 1.25rem;
  font-weight: 600;
  color: var(--rs-text-primary);
}

.agent-welcome-text {
  margin: 0 0 16px;
  font-size: 0.9rem;
  color: var(--rs-text-secondary);
}

.agent-suggestions {
  display: flex;
  flex-wrap: wrap;
  justify-content: center;
  gap: 10px;
  max-width: 860px;
}

.agent-suggestion {
  display: inline-flex;
  align-items: center;
  gap: 7px;
  padding: 9px 13px;
  border: 1px solid var(--rs-border-light);
  border-radius: 10px;
  background: var(--rs-surface);
  color: var(--rs-text-regular);
  font-size: 0.86rem;
  line-height: 1.35;
  text-align: left;
  cursor: pointer;
  transition:
    border-color 0.15s ease,
    color 0.15s ease,
    transform 0.15s ease;
}

.agent-suggestion:hover:not(:disabled) {
  border-color: var(--rs-primary);
  color: var(--rs-primary);
  transform: translateY(-1px);
}

.agent-suggestion:disabled {
  opacity: 0.55;
  cursor: not-allowed;
}

.agent-msg {
  display: flex;
  align-items: flex-start;
  gap: 10px;
  margin-bottom: 18px;
}

.agent-msg-user {
  flex-direction: row-reverse;
}

.agent-avatar {
  display: flex;
  align-items: center;
  justify-content: center;
  flex: 0 0 30px;
  width: 30px;
  height: 30px;
  border-radius: 50%;
  background: var(--rs-primary-light);
  color: var(--rs-primary);
}

.agent-avatar-user {
  background: var(--rs-border-light);
  color: var(--rs-text-regular);
}

.agent-bubble {
  min-width: 0;
  max-width: min(860px, calc(100% - 44px));
  padding: 12px 15px;
  border: 1px solid var(--rs-border-lighter);
  border-radius: 12px;
  background: var(--rs-surface);
  color: var(--rs-text-primary);
  overflow-wrap: anywhere;
}

.agent-msg-user .agent-bubble {
  border-color: var(--rs-primary-border);
  background: var(--rs-primary-lighter);
}

.agent-user-text {
  white-space: pre-wrap;
  line-height: 1.6;
}

.agent-thinking {
  display: flex;
  align-items: center;
  gap: 8px;
  color: var(--rs-text-secondary);
  font-size: 0.88rem;
  padding: 2px 0;
}

.agent-answer {
  font-size: 0.93rem;
  line-height: 1.65;
}

.agent-answer :deep(p) {
  margin: 0 0 8px;
}

.agent-answer :deep(p:last-child) {
  margin-bottom: 0;
}

.agent-answer :deep(h1),
.agent-answer :deep(h2),
.agent-answer :deep(h3),
.agent-answer :deep(h4) {
  margin: 12px 0 6px;
  line-height: 1.35;
  font-weight: 600;
}

.agent-answer :deep(h1) {
  font-size: 1.12rem;
}
.agent-answer :deep(h2) {
  font-size: 1.04rem;
}
.agent-answer :deep(h3),
.agent-answer :deep(h4) {
  font-size: 0.96rem;
}

.agent-answer :deep(ul),
.agent-answer :deep(ol) {
  margin: 4px 0 8px;
  padding-left: 22px;
}

.agent-answer :deep(li) {
  margin: 3px 0;
}

.agent-answer :deep(code) {
  padding: 1px 5px;
  border-radius: 4px;
  background: var(--rs-bg-light);
  font-size: 0.86em;
  font-family: Consolas, 'SFMono-Regular', Menlo, monospace;
}

.agent-answer :deep(pre.md-code) {
  margin: 8px 0;
  padding: 10px 12px;
  border-radius: 8px;
  background: var(--rs-bg-light);
  overflow-x: auto;
  font-size: 0.82rem;
  line-height: 1.5;
}

.agent-answer :deep(pre.md-code code) {
  padding: 0;
  background: transparent;
  font-size: inherit;
}

.agent-answer :deep(.md-table-wrap) {
  margin: 8px 0;
  overflow-x: auto;
}

.agent-answer :deep(table) {
  border-collapse: collapse;
  font-size: 0.84rem;
  min-width: 50%;
}

.agent-answer :deep(th),
.agent-answer :deep(td) {
  padding: 6px 10px;
  border: 1px solid var(--rs-border-light);
  text-align: left;
  white-space: nowrap;
}

.agent-answer :deep(th) {
  background: var(--rs-bg-light);
  font-weight: 600;
}

.agent-steps {
  margin-top: 10px;
  display: flex;
  flex-direction: column;
  gap: 5px;
}

.agent-step {
  border: 1px solid var(--rs-border-lighter);
  border-radius: 8px;
  background: var(--rs-bg-light);
  font-size: 0.82rem;
}

.agent-step > summary {
  display: flex;
  align-items: center;
  gap: 6px;
  padding: 7px 10px;
  cursor: pointer;
  list-style: none;
  color: var(--rs-text-regular);
}

.agent-step > summary::-webkit-details-marker {
  display: none;
}

.agent-step-title {
  font-weight: 600;
  flex-shrink: 0;
}

.agent-step-summary {
  color: var(--rs-text-secondary);
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.agent-step-error > summary {
  color: var(--rs-danger);
}

.agent-step-body {
  padding: 0 10px 10px;
}

.agent-step-label {
  margin: 6px 0 3px;
  font-size: 0.75rem;
  color: var(--rs-text-secondary);
}

.agent-step-body pre,
.artifact-details pre {
  margin: 0;
  padding: 9px 10px;
  max-height: 280px;
  overflow: auto;
  border-radius: 6px;
  background: var(--rs-surface);
  color: var(--rs-text-regular);
  font-size: 0.78rem;
  line-height: 1.5;
  white-space: pre-wrap;
  word-break: break-word;
}

.agent-artifact {
  margin-top: 10px;
  padding: 11px 12px;
  border: 1px solid var(--rs-border-light);
  border-left: 3px solid var(--rs-primary);
  border-radius: 8px;
  background: var(--rs-surface);
}

.artifact-head {
  display: flex;
  align-items: center;
  gap: 7px;
  flex-wrap: wrap;
}

.artifact-title {
  font-weight: 600;
  font-size: 0.93rem;
}

.artifact-summary {
  margin-top: 4px;
  color: var(--rs-text-secondary);
  font-size: 0.83rem;
  white-space: pre-wrap;
}

.artifact-details {
  margin-top: 7px;
  font-size: 0.82rem;
}

.draft-layout-preview {
  margin-top: 8px;
}

.draft-layout-title {
  margin-bottom: 4px;
  font-size: 0.75rem;
  color: var(--rs-text-placeholder);
}

.draft-layout-svg {
  display: block;
  width: 100%;
  max-width: 460px;
  height: auto;
  border-radius: 10px;
}

.draft-layout-canvas {
  fill: var(--rs-bg-light);
  stroke: var(--rs-border-light);
  stroke-width: 2;
}

.draft-layout-card {
  fill: var(--rs-surface);
  stroke: var(--rs-primary);
  stroke-width: 2;
}

.draft-layout-label {
  font-size: 22px;
  font-weight: 600;
  fill: var(--rs-text-primary);
}

.artifact-details > summary {
  cursor: pointer;
  color: var(--rs-primary);
}

.artifact-details pre {
  margin-top: 6px;
  background: var(--rs-bg-light);
}

.artifact-actions {
  display: flex;
  align-items: center;
  gap: 9px;
  flex-wrap: wrap;
  margin-top: 9px;
}

.artifact-ok {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  font-size: 0.82rem;
  color: var(--rs-success);
}

.artifact-ok a {
  color: var(--rs-primary);
  text-decoration: underline;
}

.artifact-fail {
  font-size: 0.82rem;
  color: var(--rs-danger);
  white-space: pre-wrap;
}

.agent-sql {
  margin-top: 6px;
  padding: 7px 9px;
  border-radius: 6px;
  background: var(--rs-bg-light);
  font-size: 0.78rem;
  overflow-x: auto;
  white-space: pre-wrap;
  word-break: break-word;
}

.agent-sql code {
  font-family: Consolas, 'SFMono-Regular', Menlo, monospace;
}

.agent-table-wrap {
  margin-top: 8px;
  overflow-x: auto;
  max-height: 340px;
  border: 1px solid var(--rs-border-lighter);
  border-radius: 6px;
}

.agent-data-table {
  width: 100%;
  border-collapse: collapse;
  font-size: 0.82rem;
}

.agent-data-table th,
.agent-data-table td {
  padding: 6px 10px;
  border-bottom: 1px solid var(--rs-border-lighter);
  text-align: left;
  white-space: nowrap;
}

.agent-data-table th {
  position: sticky;
  top: 0;
  background: var(--rs-bg-light);
  font-weight: 600;
  color: var(--rs-text-regular);
}

.agent-data-table tr:last-child td {
  border-bottom: none;
}

.agent-truncated {
  margin-top: 8px;
  color: var(--rs-warning);
}

.agent-error {
  margin-top: 8px;
  padding: 8px 10px;
  border-radius: 6px;
  background: var(--rs-danger-light);
  color: var(--rs-danger);
  font-size: 0.85rem;
  white-space: pre-wrap;
}

.agent-composer {
  display: flex;
  flex-direction: column;
  gap: 8px;
  padding: 13px 16px;
  border-top: 1px solid var(--rs-border-lighter);
  background: var(--rs-surface);
}

.agent-composer-row {
  display: flex;
  align-items: flex-end;
  gap: 10px;
}

.agent-composer-row > :first-child {
  flex: 1 1 auto;
}

.agent-file-input {
  display: none;
}

.agent-attachment-bar {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
}

.agent-attachment-chip {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  padding: 3px 4px 3px 6px;
  border: 1px solid var(--rs-border-light);
  border-radius: 8px;
  background: var(--rs-bg-light);
  font-size: 0.8rem;
  color: var(--rs-text-regular);
}

.agent-attachment-thumb {
  width: 30px;
  height: 22px;
  object-fit: cover;
  border-radius: 4px;
}

.agent-attachment-name {
  max-width: 220px;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.agent-attach-error {
  font-size: 0.8rem;
  color: var(--rs-danger);
}

.agent-user-attachments {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  margin-top: 6px;
}

.agent-user-attachment {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 2px 8px;
  border-radius: 999px;
  background: rgba(255, 255, 255, 0.16);
  font-size: 0.75rem;
}

.agent-footnote {
  margin-top: 9px;
  line-height: 1.5;
}

.agent-context {
  display: flex;
  align-items: center;
  gap: 12px;
  flex-wrap: wrap;
  margin-bottom: 10px;
}

.agent-workflow-toggle {
  flex: 0 0 auto;
  margin-left: auto;
}

.agent-sql-toggle {
  flex: 0 0 auto;
  margin-left: 0;
}

.agent-workflow {
  margin-top: 10px;
  padding: 8px 10px;
  border: 1px solid var(--rs-border-light);
  border-radius: 8px;
  background: var(--rs-bg-light);
}

.agent-workflow > summary {
  display: flex;
  align-items: center;
  gap: 6px;
  flex-wrap: wrap;
  cursor: pointer;
  font-size: 0.84rem;
}

.workflow-body {
  margin-top: 8px;
}

.workflow-phases {
  display: flex;
  flex-wrap: wrap;
  gap: 4px;
  margin-bottom: 6px;
}

.workflow-section {
  margin-top: 6px;
}

.workflow-section-title {
  font-size: 0.8rem;
  font-weight: 600;
  color: var(--rs-text-secondary);
}

.workflow-steps {
  margin: 4px 0 0 18px;
  padding: 0;
  font-size: 0.82rem;
  line-height: 1.55;
  color: var(--rs-text-regular);
}

.workflow-step-note {
  margin-top: 3px;
  font-size: 0.8rem;
  color: var(--rs-text-secondary);
  line-height: 1.5;
}

.migration-mapping {
  display: flex;
  align-items: center;
  gap: 6px;
  flex-wrap: wrap;
  padding: 3px 0;
  font-size: 0.82rem;
}

.migration-mapping code,
.migration-issue code {
  padding: 1px 5px;
  border-radius: 4px;
  background: var(--rs-surface);
  font-size: 0.78rem;
  overflow-wrap: anywhere;
}

.migration-issue {
  display: flex;
  align-items: center;
  gap: 6px;
  flex-wrap: wrap;
  padding: 3px 0;
  font-size: 0.82rem;
  color: var(--rs-text-regular);
}

.agent-project-select {
  max-width: 240px;
  min-width: 190px;
}

.skill-list {
  display: flex;
  flex-direction: column;
  gap: 10px;
}

.skill-item {
  padding: 10px 12px;
  border: 1px solid var(--rs-border-light);
  border-left: 3px solid var(--rs-primary);
  border-radius: 8px;
  background: var(--rs-surface);
}

.skill-item-disabled {
  border-left-color: var(--rs-border-light);
  opacity: 0.72;
}

.skill-item-head {
  display: flex;
  align-items: center;
  gap: 7px;
  flex-wrap: wrap;
}

.skill-item-name {
  font-weight: 600;
  font-size: 0.92rem;
  color: var(--rs-text-primary);
}

.skill-item-content {
  margin-top: 6px;
  color: var(--rs-text-regular);
  font-size: 0.86rem;
  line-height: 1.55;
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}

.skill-form {
  padding: 12px;
  border: 1px solid var(--rs-border-light);
  border-radius: 10px;
  background: var(--rs-bg-light);
}

.health-issues {
  display: flex;
  flex-direction: column;
  gap: 8px;
  margin-top: 8px;
}

.health-issue {
  padding: 8px 10px;
  border: 1px solid var(--rs-border-light);
  border-left: 3px solid var(--rs-danger);
  border-radius: 8px;
  background: var(--rs-bg-light);
}

.health-issue.health-warning {
  border-left-color: var(--rs-warning);
}

.health-issue-head {
  display: flex;
  align-items: center;
  gap: 6px;
  flex-wrap: wrap;
  font-size: 0.82rem;
}

.health-issue-head code,
.health-suggestion code,
.review-list code {
  padding: 1px 5px;
  border-radius: 4px;
  background: var(--rs-surface);
  font-size: 0.8rem;
  overflow-wrap: anywhere;
}

.health-issue-body {
  margin-top: 4px;
  font-size: 0.86rem;
  color: var(--rs-text-regular);
}

.health-suggestion {
  margin-top: 4px;
  font-size: 0.82rem;
  color: var(--rs-text-regular);
}

.review-section {
  margin-top: 10px;
}

.review-section-title {
  margin-bottom: 6px;
  font-size: 0.82rem;
  font-weight: 600;
  color: var(--rs-text-secondary);
}

.review-row {
  padding: 6px 0;
  border-top: 1px dashed var(--rs-border-light);
}

.review-row-head {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
}

.review-list {
  margin: 4px 0 0 18px;
  padding: 0;
  font-size: 0.82rem;
  color: var(--rs-text-regular);
  line-height: 1.55;
}

.review-note {
  margin-top: 4px;
  font-size: 0.8rem;
  color: var(--rs-text-secondary);
}

.inspection-list {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.inspection-card {
  padding: 12px;
  border: 1px solid var(--rs-border-light);
  border-radius: 10px;
  background: var(--rs-surface);
}

.inspection-head {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
  margin-bottom: 6px;
}

.inspection-finding {
  padding: 8px 0;
  border-top: 1px dashed var(--rs-border-light);
}

.inspection-finding-head {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
  font-size: 0.88rem;
}

.inspection-finding-detail {
  margin-top: 3px;
  font-size: 0.82rem;
  color: var(--rs-text-regular);
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}

@media (max-width: 700px) {
  .agent-scroll {
    min-height: 360px;
    max-height: calc(100vh - 300px);
    padding: 14px;
  }

  .agent-composer {
    padding: 10px 12px;
  }

  .agent-composer .v-btn {
    min-width: 44px;
    padding: 0 12px;
  }
}
</style>
