<template>
  <div class="rs-page ms-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">{{ $t('指标快照') }}</h1>
        <p class="rs-page-subtitle">{{ $t('按项目保存一组度量值的真实结果，回看历史变化；也可以定时自动积累快照，再让 AI 分析问题与趋势。') }}</p>
      </div>
      <div class="rs-page-actions">
        <v-btn variant="outlined" prepend-icon="mdi-clock-outline" @click="openScheduleDialog">{{ $t('定时快照') }}</v-btn>
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load(true)">{{ $t('刷新') }}</v-btn>
        <v-btn color="primary" prepend-icon="mdi-camera-outline" @click="openSaveDialog">{{ $t('保存快照') }}</v-btn>
      </div>
    </div>

    <v-alert v-if="error" type="error" variant="tonal" class="mb-3">{{ error }}</v-alert>
    <v-alert v-if="notice" type="success" variant="tonal" density="compact" closable class="mb-3" @click:close="notice = ''">{{ notice }}</v-alert>

    <div class="rs-search-card">
      <div class="rs-search-row">
        <v-select
          v-model="projectFilter"
          :items="projectOptions"
          :item-title="projectFilterTitle"
          :label="$t('按项目筛选')"
          density="compact"
          variant="outlined"
          hide-details
          prepend-inner-icon="mdi-folder-outline"
          class="rs-filter-select"
          @update:model-value="onProjectChange"
        />
        <v-spacer />
        <span class="rs-count">{{ $t('共') }} <b>{{ filteredSnapshots.length }}</b> {{ $t('份快照') }}</span>
      </div>
    </div>

    <div class="ms-layout">
      <v-card class="rs-list-card ms-list">
        <v-card-title class="ms-list-title">
          <span>{{ $t('快照历史') }}</span>
          <v-progress-circular v-if="listLoading" size="14" width="2" indeterminate color="primary" />
        </v-card-title>
        <v-progress-linear v-if="loading" indeterminate color="primary" />
        <div v-if="!loading && !filteredSnapshots.length" class="rs-empty ms-empty">
          <div class="rs-empty-icon"><v-icon icon="mdi-camera-outline" size="28" /></div>
          <div class="rs-empty-title">{{ $t('还没有指标快照') }}</div>
          <div class="rs-empty-text">{{ $t('点击「保存快照」记录当前项目的度量值，或创建定时快照自动积累历史。') }}</div>
          <v-btn class="mt-4" color="primary" prepend-icon="mdi-camera-outline" @click="openSaveDialog">{{ $t('保存第一份快照') }}</v-btn>
        </div>
        <div v-else class="ms-items">
          <div
            v-for="entry in filteredSnapshots"
            :key="entry.id"
            class="ms-item"
            :class="{ active: entry.id === selectedId }"
            role="button"
            tabindex="0"
            @click="selectSnapshot(entry.id)"
            @keydown.enter="selectSnapshot(entry.id)"
          >
            <div class="ms-item-main">
              <div class="ms-item-name">{{ entry.name }}</div>
              <div class="ms-item-meta">
                <span class="ms-date">{{ asOfDate(entry.asOf) }}</span>
                <v-chip size="x-small" variant="tonal" :color="entry.source === 'schedule' ? 'teal' : 'primary'">
                  {{ entry.source === 'schedule' ? $t('定时') : $t('手动') }}
                </v-chip>
                <v-chip v-if="entry.errorCount" size="x-small" variant="tonal" color="error">
                  {{ $t('{count} 个失败', { count: entry.errorCount }) }}
                </v-chip>
              </div>
              <div v-if="entry.note" class="ms-item-note" :title="entry.note">{{ entry.note }}</div>
              <div class="ms-item-sub">
                {{ $t('{count} 个度量值', { count: entry.metricCount }) }}
                <span v-if="entry.scheduleName"> · {{ entry.scheduleName }}</span>
                <span v-else> · {{ $t('保存于') }} {{ formatDateTime(entry.createdAt) }}</span>
              </div>
            </div>
            <v-btn
              size="small"
              variant="text"
              color="error"
              icon="mdi-trash-can-outline"
              :title="$t('删除快照')"
              :aria-label="$t('删除快照')"
              :loading="busyId === entry.id"
              @click.stop="removeSnapshot(entry)"
            />
          </div>
        </div>
      </v-card>

      <div class="ms-detail">
        <template v-if="selectedSnapshot">
          <v-card class="rs-list-card ms-panel">
            <div class="ms-panel-head">
              <div>
                <div class="ms-panel-title">{{ selectedSnapshot.name }}</div>
                <div class="ms-panel-sub">
                  {{ $t('项目') }}：{{ selectedSnapshot.project }} · {{ $t('数据日期') }}：{{ asOfDate(selectedSnapshot.asOf) }}
                  · {{ $t('保存于') }} {{ formatDateTime(selectedSnapshot.createdAt) }}
                </div>
                <div v-if="selectedSnapshot.note" class="ms-panel-note">{{ selectedSnapshot.note }}</div>
              </div>
              <v-btn color="primary" variant="flat" size="small" prepend-icon="mdi-robot-outline" @click="askAi">
                {{ history?.metricName ? $t('让 AI 分析这个度量') : $t('让 AI 分析') }}
              </v-btn>
            </div>

            <v-progress-linear v-if="detailLoading" indeterminate color="primary" />
            <div class="ms-table-wrap">
              <v-table density="compact" class="ms-table">
                <thead>
                  <tr>
                    <th>{{ $t('度量值') }}</th>
                    <th>{{ $t('快照值') }}</th>
                    <th style="width: 120px">{{ $t('类型') }}</th>
                  </tr>
                </thead>
                <tbody>
                  <tr v-for="metric in snapshotMetrics" :key="metric.metricId">
                    <td>
                      <div class="ms-metric-name">{{ metric.name }}</div>
                      <span class="rs-code">{{ metric.metricId }}</span>
                    </td>
                    <td>
                      <span v-if="metric.error" class="ms-error-text">{{ $t('计算失败') }}：{{ metric.error }}</span>
                      <span v-else class="ms-value">{{ displayMetric(metric) }}</span>
                    </td>
                    <td>
                      <span v-if="metric.error" class="text-caption rs-muted">{{ $t('未计入统计') }}</span>
                      <v-chip v-else-if="metric.isSeries" size="x-small" variant="tonal" color="orange">{{ $t('序列') }}</v-chip>
                      <v-chip v-else size="x-small" variant="tonal">{{ $t('标量') }}</v-chip>
                    </td>
                  </tr>
                </tbody>
              </v-table>
            </div>
            <div v-if="selectedSnapshotParams.length" class="ms-params">
              <span class="text-caption rs-muted">{{ $t('参数口径') }}：</span>
              <v-chip v-for="param in selectedSnapshotParams" :key="param.name" size="x-small" variant="outlined" class="mr-1 mb-1">
                {{ param.name }} = {{ param.value }}
              </v-chip>
            </div>
          </v-card>

          <v-card class="rs-list-card ms-panel ms-history">
            <div class="ms-history-head">
              <div>
                <div class="ms-panel-title">{{ $t('度量历史') }}</div>
                <div class="ms-panel-sub">{{ $t('历史只包含已经保存的快照；不会补齐或推测没有捕获过的日期。') }}</div>
              </div>
              <v-select
                v-model="selectedMetricId"
                :items="snapshotMetrics"
                item-title="name"
                item-value="metricId"
                :label="$t('选择度量值')"
                density="compact"
                variant="outlined"
                hide-details
                class="ms-history-select"
                @update:model-value="loadHistory"
              />
            </div>

            <v-progress-linear v-if="historyLoading" indeterminate color="primary" />
            <template v-if="history">
              <v-alert v-if="history.quality?.warnings?.length" type="info" variant="tonal" density="compact" class="mt-3 ms-warnings">
                <div v-for="(warning, index) in history.quality.warnings" :key="index">{{ warning }}</div>
              </v-alert>

              <template v-if="history.isSeries">
                <div v-if="!history.series?.length" class="ms-empty-inline">{{ $t('没有可比较的分类数值。') }}</div>
                <div v-else class="ms-table-wrap mt-3">
                  <v-table density="compact" class="ms-table">
                    <thead>
                      <tr>
                        <th>{{ $t('类别') }}</th>
                        <th>{{ $t('首次值') }}</th>
                        <th>{{ $t('最近值') }}</th>
                        <th>{{ $t('变化量') }}</th>
                        <th>{{ $t('变化率') }}</th>
                      </tr>
                    </thead>
                    <tbody>
                      <tr v-for="item in history.series" :key="item.category">
                        <td>{{ item.category || $t('（空）') }}</td>
                        <td>{{ fmtNumber(item.firstValue) }}</td>
                        <td>{{ fmtNumber(item.lastValue) }}</td>
                        <td :class="deltaClass(item.delta)">{{ fmtDelta(item.delta) }}</td>
                        <td :class="deltaClass(item.delta)">{{ fmtPct(item.deltaPct) }}</td>
                      </tr>
                    </tbody>
                  </v-table>
                </div>
              </template>

              <template v-else>
                <div v-if="history.summary?.validPoints" class="ms-stats">
                  <div class="ms-stat">
                    <div class="ms-stat-label">{{ $t('首末变化') }}</div>
                    <div class="ms-stat-value" :class="deltaClass(history.summary.delta)">
                      {{ fmtDelta(history.summary.delta) }}
                      <span class="ms-stat-sub">{{ fmtPct(history.summary.deltaPct) }}</span>
                    </div>
                    <div class="ms-stat-hint">{{ fmtNumber(history.summary.firstValue) }} → {{ fmtNumber(history.summary.lastValue) }}</div>
                  </div>
                  <div class="ms-stat">
                    <div class="ms-stat-label">{{ $t('区间') }}</div>
                    <div class="ms-stat-value">{{ fmtNumber(history.summary.minValue) }} ~ {{ fmtNumber(history.summary.maxValue) }}</div>
                    <div class="ms-stat-hint">{{ $t('平均') }} {{ fmtNumber(history.summary.average) }} · {{ $t('{count} 个有效点', { count: history.summary.validPoints }) }}</div>
                  </div>
                  <div class="ms-stat">
                    <div class="ms-stat-label">{{ $t('变化次数') }}</div>
                    <div class="ms-stat-value">{{ $t('升 {up} / 降 {down} / 平 {flat}', { up: history.summary.upCount, down: history.summary.downCount, flat: history.summary.flatCount }) }}</div>
                    <div class="ms-stat-hint">{{ $t('最长连升 {up} · 连降 {down}', { up: history.summary.longestUp, down: history.summary.longestDown }) }}</div>
                  </div>
                  <div class="ms-stat">
                    <div class="ms-stat-label">{{ $t('线性趋势') }}</div>
                    <div class="ms-stat-value">{{ trendText }}</div>
                    <div class="ms-stat-hint">
                      <template v-if="history.summary.slopePer30Days !== null && history.summary.slopePer30Days !== undefined">
                        {{ $t('每 30 天') }} {{ fmtDelta(history.summary.slopePer30Days) }} · R² {{ fmtNumber(history.summary.r2, 3) }}
                      </template>
                      <template v-else>{{ $t('有效点少于 3 个，不计算斜率') }}</template>
                    </div>
                  </div>
                </div>

                <div v-if="chartGeometry" class="ms-chart">
                  <svg :viewBox="`0 0 ${chartGeometry.width} ${chartGeometry.height}`" role="img" :aria-label="$t('度量历史趋势图')">
                    <line
                      v-for="line in chartGeometry.grid"
                      :key="line"
                      :x1="chartGeometry.pad"
                      :x2="chartGeometry.width - chartGeometry.pad"
                      :y1="line"
                      :y2="line"
                      class="ms-chart-grid"
                    />
                    <polyline :points="chartGeometry.polyline" class="ms-chart-line" />
                    <circle
                      v-for="(point, index) in chartGeometry.points"
                      :key="index"
                      :cx="point.x"
                      :cy="point.y"
                      :r="index === chartGeometry.points.length - 1 ? 4.5 : 3"
                      class="ms-chart-dot"
                      :class="{ last: index === chartGeometry.points.length - 1 }"
                    />
                  </svg>
                  <div class="ms-chart-axis">
                    <span>{{ asOfDate(chartGeometry.points[0]?.date) }}</span>
                    <span>{{ asOfDate(chartGeometry.points[chartGeometry.points.length - 1]?.date) }}</span>
                  </div>
                </div>

                <div v-if="!history.points?.length" class="ms-empty-inline">{{ $t('该度量在这些快照中没有值。') }}</div>
                <div v-else class="ms-table-wrap mt-3">
                  <v-table density="compact" class="ms-table">
                    <thead>
                      <tr>
                        <th>{{ $t('数据日期') }}</th>
                        <th>{{ $t('快照') }}</th>
                        <th>{{ $t('值') }}</th>
                        <th>{{ $t('变化量') }}</th>
                        <th>{{ $t('变化率') }}</th>
                      </tr>
                    </thead>
                    <tbody>
                      <tr v-for="point in history.points" :key="point.snapshotId">
                        <td>{{ asOfDate(point.asOf) }}</td>
                        <td>
                          {{ point.snapshotName }}
                          <v-chip v-if="point.source === 'schedule'" size="x-small" variant="tonal" color="teal" class="ml-1">{{ $t('定时') }}</v-chip>
                        </td>
                        <td>
                          <span v-if="point.error" class="ms-error-text">{{ $t('计算失败') }}</span>
                          <span v-else>{{ metricDisplayText(point.display) }}</span>
                        </td>
                        <td :class="deltaClass(point.delta)">{{ fmtDelta(point.delta) }}</td>
                        <td :class="deltaClass(point.delta)">{{ fmtPct(point.deltaPct) }}</td>
                      </tr>
                    </tbody>
                  </v-table>
                </div>
              </template>
            </template>
            <div v-else-if="!historyLoading" class="ms-empty-inline">{{ $t('选择上方的一个度量值查看它的历史。') }}</div>
          </v-card>
        </template>

        <v-card v-else class="rs-list-card ms-panel ms-detail-empty">
          <div class="rs-empty">
            <div class="rs-empty-icon"><v-icon icon="mdi-chart-timeline-variant" size="30" /></div>
            <div class="rs-empty-title">{{ $t('选择一份快照查看详情') }}</div>
            <div class="rs-empty-text">{{ $t('快照中的每个度量值都可以查看随时间变化的数值、变化量与趋势。') }}</div>
          </div>
        </v-card>
      </div>
    </div>

    <!-- Manual capture -->
    <v-dialog v-model="saveDialog" max-width="680">
      <v-card>
        <v-card-title>{{ $t('保存指标快照') }}</v-card-title>
        <v-card-text>
          <div class="d-flex ga-2 flex-wrap mb-2">
            <v-select
              v-model="saveForm.project"
              :items="allProjectNames"
              :label="$t('所属项目')"
              density="compact"
              variant="outlined"
              hide-details
              style="min-width: 180px"
              @update:model-value="onSaveProjectChange"
            />
            <v-text-field v-model="saveForm.asOf" type="date" :label="$t('数据日期')" density="compact" variant="outlined" hide-details style="max-width: 170px" />
            <v-text-field v-model="saveForm.name" :label="$t('快照名称（可选）')" density="compact" variant="outlined" hide-details :placeholder="$t('默认使用日期命名')" style="min-width: 220px" />
          </div>
          <v-textarea v-model="saveForm.note" :label="$t('备注（可选）')" rows="2" density="compact" variant="outlined" hide-details class="mt-3 mb-2" />
          <div class="d-flex align-center ga-3 mt-3">
            <v-switch v-model="saveForm.allMetrics" :label="$t('保存项目内全部度量值')" color="primary" density="compact" hide-details />
            <span class="text-caption rs-muted">{{ $t('当前项目共 {count} 个度量值', { count: saveProjectMetrics.length }) }}</span>
          </div>
          <div v-if="!saveForm.allMetrics" class="ms-metric-picker mt-2">
            <div v-if="!saveProjectMetrics.length" class="text-caption rs-muted">{{ $t('该项目还没有度量值。') }}</div>
            <v-checkbox
              v-for="metric in saveProjectMetrics"
              :key="metric.id"
              v-model="saveForm.metricIds"
              :value="metric.id"
              :label="`${metric.name}（${metric.id}）`"
              density="compact"
              hide-details
              color="primary"
            />
          </div>
          <v-alert v-if="saveError" type="error" variant="tonal" density="compact" class="mt-3">{{ saveError }}</v-alert>
          <div class="text-caption rs-muted mt-3">{{ $t('快照会保存计算引擎此刻返回的真实结果；某个度量计算失败时会单独记录失败原因，不会写成 0。') }}</div>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" :disabled="saving" @click="saveDialog = false">{{ $t('取消') }}</v-btn>
          <v-btn color="primary" :loading="saving" @click="saveSnapshot">{{ $t('保存快照') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <!-- Schedules -->
    <v-dialog v-model="scheduleDialog" max-width="920">
      <v-card>
        <v-card-title class="d-flex align-center ga-2">
          <v-icon icon="mdi-clock-outline" />
          <span>{{ $t('定时快照') }}</span>
          <v-spacer />
          <v-btn size="small" variant="text" icon="mdi-close" :title="$t('关闭')" :aria-label="$t('关闭')" @click="scheduleDialog = false" />
        </v-card-title>
        <v-card-text class="ms-schedule-dialog">
          <div class="text-caption rs-muted mb-2">{{ $t('到点后按项目自动保存一份快照；选择「全部度量值」时，每次运行都会包含届时项目内的全部度量值。') }}</div>
          <div v-if="!schedules.length" class="ms-empty-inline mb-3">{{ $t('还没有定时快照计划。') }}</div>
          <v-table v-else density="compact" class="ms-table">
            <thead>
              <tr>
                <th>{{ $t('名称') }}</th>
                <th>{{ $t('项目') }}</th>
                <th>{{ $t('频率') }}</th>
                <th>{{ $t('度量范围') }}</th>
                <th>{{ $t('上次运行') }}</th>
                <th style="width: 190px" />
              </tr>
            </thead>
            <tbody>
              <tr v-for="item in schedules" :key="item.id">
                <td><b>{{ item.name }}</b></td>
                <td>{{ item.project }}</td>
                <td>{{ scheduleFrequencyText(item) }}</td>
                <td>
                  <span v-if="!item.metricIds?.length">{{ $t('全部度量值') }}</span>
                  <span v-else>{{ $t('{count} 个度量值', { count: item.metricIds.length }) }}</span>
                </td>
                <td>
                  <div class="d-flex align-center ga-1">
                    <v-switch
                      :model-value="item.enabled"
                      density="compact"
                      hide-details
                      color="primary"
                      :loading="scheduleBusy === item.id"
                      @update:model-value="(value) => toggleSchedule(item, !!value)"
                    />
                    <span class="text-caption rs-muted">{{ scheduleStatusText(item) }}</span>
                  </div>
                </td>
                <td class="text-right">
                  <v-btn size="x-small" variant="text" :disabled="scheduleBusy === item.id" @click="runScheduleNow(item)">{{ $t('立即运行') }}</v-btn>
                  <v-btn size="x-small" variant="text" @click="editSchedule(item)">{{ $t('编辑') }}</v-btn>
                  <v-btn size="x-small" variant="text" color="error" @click="removeSchedule(item)">{{ $t('删除') }}</v-btn>
                </td>
              </tr>
            </tbody>
          </v-table>

          <v-divider class="my-4" />
          <div class="text-subtitle-2 mb-2">{{ scheduleForm.id ? $t('编辑定时快照') : $t('新建定时快照') }}</div>
          <div class="d-flex ga-2 flex-wrap mb-2">
            <v-text-field v-model="scheduleForm.name" :label="$t('计划名称')" density="compact" variant="outlined" hide-details style="min-width: 220px" />
            <v-select
              v-model="scheduleForm.project"
              :items="allProjectNames"
              :label="$t('所属项目')"
              density="compact"
              variant="outlined"
              hide-details
              style="min-width: 160px"
              @update:model-value="scheduleForm.metricIds = []"
            />
            <v-switch v-model="scheduleForm.enabled" :label="$t('启用')" color="primary" density="compact" hide-details />
          </div>
          <div class="d-flex ga-2 flex-wrap items-center mb-2">
            <v-select v-model="scheduleForm.frequency" :items="frequencyOptions" item-title="title" item-value="value" :label="$t('频率')" density="compact" variant="outlined" hide-details style="max-width: 130px" />
            <v-select
              v-if="scheduleForm.frequency === 'weekly'"
              v-model="scheduleForm.dayOfWeek"
              :items="weekdayOptions"
              item-title="title"
              item-value="value"
              :label="$t('星期')"
              density="compact"
              variant="outlined"
              hide-details
              style="max-width: 120px"
            />
            <v-text-field
              v-if="scheduleForm.frequency === 'monthly'"
              v-model.number="scheduleForm.dayOfMonth"
              type="number"
              min="1"
              max="31"
              :label="$t('每月几号')"
              density="compact"
              variant="outlined"
              hide-details
              style="max-width: 120px"
            />
            <v-text-field v-model="scheduleForm.time" :label="$t('执行时间')" placeholder="08:30" density="compact" variant="outlined" hide-details style="max-width: 120px" />
          </div>
          <div class="d-flex align-center ga-3">
            <v-switch v-model="scheduleForm.allMetrics" :label="$t('全部度量值（运行时的项目度量）')" color="primary" density="compact" hide-details />
            <span class="text-caption rs-muted">{{ $t('当前项目共 {count} 个度量值', { count: scheduleProjectMetrics.length }) }}</span>
          </div>
          <div v-if="!scheduleForm.allMetrics" class="ms-metric-picker mt-2">
            <div v-if="!scheduleProjectMetrics.length" class="text-caption rs-muted">{{ $t('该项目还没有度量值。') }}</div>
            <v-checkbox
              v-for="metric in scheduleProjectMetrics"
              :key="metric.id"
              v-model="scheduleForm.metricIds"
              :value="metric.id"
              :label="`${metric.name}（${metric.id}）`"
              density="compact"
              hide-details
              color="primary"
            />
          </div>
          <v-alert v-if="scheduleError" type="error" variant="tonal" density="compact" class="mt-3">{{ scheduleError }}</v-alert>
          <div class="text-caption rs-muted mt-3">{{ $t('定时快照由后台调度器按服务器本地时间触发；快照记录实际运行当天为数据日期。') }}</div>
        </v-card-text>
        <v-card-actions>
          <v-btn variant="text" prepend-icon="mdi-restart" @click="resetScheduleForm">{{ $t('新建 / 重置') }}</v-btn>
          <v-spacer />
          <v-btn variant="text" @click="scheduleDialog = false">{{ $t('关闭') }}</v-btn>
          <v-btn color="primary" :loading="savingSchedule" @click="saveSchedule">{{ $t('保存计划') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { apiFetch } from '../lib/api'
import { ALL_PROJECTS, projectFilterTitle, useProjectFilter } from '../lib/projectFilter'
import { formatDateTime, metricDisplayText } from '../lib/format'
import { t } from '../i18n'

type MetricSnapshotEntry = {
  id: string
  project: string
  name: string
  note?: string | null
  asOf: string
  createdAt: string
  source: string
  scheduleId?: string | null
  scheduleName?: string | null
  metricCount: number
  errorCount: number
  metricIds?: string[]
}

type SnapshotValue = {
  metricId: string
  name: string
  isSeries: boolean
  value?: unknown
  display: string
  format?: string
  unit?: string | null
  series?: { name: string; categories: string[]; values: number[] } | null
  error?: string | null
}

type MetricSnapshot = MetricSnapshotEntry & {
  params?: Record<string, string>
  metrics: Record<string, SnapshotValue>
}

type HistoryPoint = {
  snapshotId: string
  snapshotName: string
  source: string
  asOf: string
  isSeries: boolean
  value?: unknown
  numeric?: number | null
  display: string
  delta?: number | null
  deltaPct?: number | null
  error?: string | null
}

type History = {
  metricId: string
  metricName: string
  project: string
  isSeries: boolean
  points: HistoryPoint[]
  series: Array<{
    category: string
    pointCount: number
    missingCount: number
    firstValue?: number | null
    lastValue?: number | null
    delta?: number | null
    deltaPct?: number | null
  }>
  summary: {
    validPoints: number
    firstValue?: number | null
    lastValue?: number | null
    delta?: number | null
    deltaPct?: number | null
    minValue?: number | null
    maxValue?: number | null
    average?: number | null
    upCount: number
    downCount: number
    flatCount: number
    longestUp: number
    longestDown: number
    slopePer30Days?: number | null
    r2?: number | null
    trendDirection: string
  }
  quality: {
    warnings?: string[]
    snapshotCount: number
    presentCount: number
    missingCount: number
    errorCount: number
  }
}

type MetricSnapshotSchedule = {
  id: string
  name: string
  project: string
  metricIds: string[]
  frequency: string
  dayOfWeek: number
  dayOfMonth: number
  time: string
  enabled: boolean
  version: number
  lastRunAt?: string | null
  lastStatus?: string | null
  lastMessage?: string | null
  lastSnapshotId?: string | null
}

const route = useRoute()
const router = useRouter()
const { projectFilter, projectOptions, setProjectNames, onProjectChange } = useProjectFilter()

const loading = ref(true)
const listLoading = ref(false)
const error = ref('')
const notice = ref('')
const metrics = ref<any[]>([])
const snapshots = ref<MetricSnapshotEntry[]>([])
const schedules = ref<MetricSnapshotSchedule[]>([])
const allProjectNames = ref<string[]>(['默认项目'])

const selectedId = ref('')
const selectedSnapshot = ref<MetricSnapshot | null>(null)
const detailLoading = ref(false)
const busyId = ref('')

const selectedMetricId = ref('')
const history = ref<History | null>(null)
const historyLoading = ref(false)
let historyRequest = 0

const saveDialog = ref(false)
const saving = ref(false)
const saveError = ref('')
const saveForm = ref({
  project: '默认项目',
  asOf: '',
  name: '',
  note: '',
  allMetrics: true,
  metricIds: [] as string[],
})

const scheduleDialog = ref(false)
const savingSchedule = ref(false)
const scheduleError = ref('')
const scheduleBusy = ref('')
const scheduleForm = ref({
  id: '',
  version: 0,
  name: '',
  project: '默认项目',
  allMetrics: true,
  metricIds: [] as string[],
  frequency: 'daily',
  dayOfWeek: 1,
  dayOfMonth: 1,
  time: '08:30',
  enabled: true,
})

const frequencyOptions = computed(() => [
  { title: t('每天'), value: 'daily' },
  { title: t('每周'), value: 'weekly' },
  { title: t('每月'), value: 'monthly' },
])
const weekdayOptions = computed(() => [
  { title: t('周一'), value: 1 }, { title: t('周二'), value: 2 }, { title: t('周三'), value: 3 },
  { title: t('周四'), value: 4 }, { title: t('周五'), value: 5 }, { title: t('周六'), value: 6 }, { title: t('周日'), value: 7 },
])

const filteredSnapshots = computed(() =>
  projectFilter.value === ALL_PROJECTS
    ? snapshots.value
    : snapshots.value.filter((entry) => (entry.project || '默认项目') === projectFilter.value),
)
const snapshotMetrics = computed(() =>
  Object.values(selectedSnapshot.value?.metrics || {}) as SnapshotValue[],
)
const selectedSnapshotParams = computed(() =>
  Object.entries(selectedSnapshot.value?.params || {})
    .filter(([, value]) => value !== undefined && value !== null && String(value).trim() !== '')
    .map(([name, value]) => ({ name, value })),
)
const saveProjectMetrics = computed(() =>
  metrics.value.filter((metric) => (metric.project || '默认项目') === (saveForm.value.project || '默认项目')),
)
const scheduleProjectMetrics = computed(() =>
  metrics.value.filter((metric) => (metric.project || '默认项目') === (scheduleForm.value.project || '默认项目')),
)

const trendText = computed(() => {
  const direction = history.value?.summary?.trendDirection
  if (direction === 'up') return t('上升')
  if (direction === 'down') return t('下降')
  if (direction === 'flat') return t('基本持平')
  return t('数据不足')
})

type ChartPoint = { x: number; y: number; date: string }
const chartGeometry = computed(() => {
  const points = (history.value?.points || []).filter(
    (point) => !point.error && !point.isSeries && point.numeric !== null && point.numeric !== undefined,
  )
  if (points.length < 2) return null
  const width = 600
  const height = 140
  const pad = 18
  const times = points.map((point) => new Date(point.asOf).getTime())
  const values = points.map((point) => Number(point.numeric))
  const minTime = Math.min(...times)
  const maxTime = Math.max(...times)
  const minValue = Math.min(...values)
  const maxValue = Math.max(...values)
  const timeSpan = maxTime - minTime || 1
  const valueSpan = maxValue - minValue || Math.max(Math.abs(maxValue), 1)
  const coords: ChartPoint[] = points.map((point, index) => ({
    x: pad + ((times[index] - minTime) / timeSpan) * (width - pad * 2),
    y: height - pad - ((values[index] - minValue) / valueSpan) * (height - pad * 2),
    date: point.asOf,
  }))
  const grid = [0.25, 0.5, 0.75].map((ratio) => pad + ratio * (height - pad * 2))
  return {
    width,
    height,
    pad,
    points: coords,
    grid,
    polyline: coords.map((point) => `${point.x.toFixed(1)},${point.y.toFixed(1)}`).join(' '),
  }
})

function pad2(value: number) {
  return String(value).padStart(2, '0')
}

function todayInput() {
  const now = new Date()
  return `${now.getFullYear()}-${pad2(now.getMonth() + 1)}-${pad2(now.getDate())}`
}

function asOfDate(value?: string | null) {
  if (!value) return '—'
  const text = String(value)
  return /^\d{4}-\d{2}-\d{2}/.test(text) ? text.slice(0, 10) : text
}

function displayMetric(metric: SnapshotValue) {
  return metricDisplayText(metric.display, metric.series?.categories?.length) || '—'
}

function fmtNumber(value: unknown, digits = 2) {
  if (value === null || value === undefined || value === '') return '—'
  const number = Number(value)
  if (!Number.isFinite(number)) return String(value)
  return number.toLocaleString(undefined, { maximumFractionDigits: digits })
}

function fmtDelta(value: unknown) {
  if (value === null || value === undefined) return '—'
  const number = Number(value)
  if (!Number.isFinite(number)) return '—'
  const text = fmtNumber(Math.abs(number))
  if (number > 0) return `+${text}`
  if (number < 0) return `-${text}`
  return '0'
}

function fmtPct(value: unknown) {
  if (value === null || value === undefined) return '—'
  const number = Number(value)
  if (!Number.isFinite(number)) return '—'
  const text = `${Math.abs(number).toFixed(2)}%`
  if (number > 0) return `+${text}`
  if (number < 0) return `-${text}`
  return text
}

function deltaClass(value?: number | null) {
  if (value === null || value === undefined) return ''
  return value > 0 ? 'ms-up' : value < 0 ? 'ms-down' : ''
}

function scheduleFrequencyText(item: MetricSnapshotSchedule) {
  if (item.frequency === 'daily') return t('每天 {time}', { time: item.time })
  if (item.frequency === 'weekly') {
    const day = weekdayOptions.value.find((option) => option.value === item.dayOfWeek)?.title || ''
    return t('每周{day} {time}', { day, time: item.time })
  }
  return t('每月 {day} 号 {time}', { day: item.dayOfMonth, time: item.time })
}

function scheduleStatusText(item: MetricSnapshotSchedule) {
  if (!item.lastRunAt) return t('尚未运行')
  const label = item.lastStatus === 'ok' ? t('成功') : item.lastStatus === 'failed' ? t('失败') : String(item.lastStatus || '')
  return `${label} · ${formatDateTime(item.lastRunAt)}`
}

async function load(showSpinner = false) {
  if (showSpinner) loading.value = true
  error.value = ''
  try {
    const [metricList, projectList, scheduleList] = await Promise.all([
      apiFetch<any[]>('/api/metrics'),
      apiFetch<any[]>('/api/projects').catch(() => []),
      apiFetch<MetricSnapshotSchedule[]>('/api/metric-snapshot-schedules'),
    ])
    metrics.value = metricList || []
    schedules.value = scheduleList || []
    const names = new Set<string>(['默认项目'])
    for (const project of projectList || []) names.add(project.name || project.id)
    for (const metric of metrics.value) names.add(metric.project || '默认项目')
    for (const schedule of schedules.value) names.add(schedule.project || '默认项目')
    allProjectNames.value = Array.from(names).filter(Boolean).sort((a, b) => a.localeCompare(b, 'zh-CN'))
    setProjectNames(allProjectNames.value)
    await fetchSnapshots()
    const current = filteredSnapshots.value.find((entry) => entry.id === selectedId.value)
    if (current) await selectSnapshot(current.id)
    else if (filteredSnapshots.value.length) await selectSnapshot(filteredSnapshots.value[0].id)
    else clearSelection()
    if (route.query.save === '1') {
      openSaveDialog()
      const query = { ...route.query }
      delete query.save
      void router.replace({ query })
    }
  } catch (e: any) {
    error.value = e?.message || t('加载失败')
  } finally {
    loading.value = false
  }
}

async function fetchSnapshots() {
  listLoading.value = true
  try {
    snapshots.value = await apiFetch<MetricSnapshotEntry[]>('/api/metric-snapshots?limit=300') || []
  } catch (e: any) {
    error.value = e?.message || t('加载失败')
  } finally {
    listLoading.value = false
  }
}

async function refreshSnapshots(preferId?: string) {
  await fetchSnapshots()
  const target =
    filteredSnapshots.value.find((entry) => preferId && entry.id === preferId) ||
    filteredSnapshots.value.find((entry) => entry.id === selectedId.value) ||
    filteredSnapshots.value[0]
  if (target) await selectSnapshot(target.id)
  else clearSelection()
}

function clearSelection() {
  selectedId.value = ''
  selectedSnapshot.value = null
  selectedMetricId.value = ''
  history.value = null
}

async function selectSnapshot(id: string) {
  if (!id) return
  selectedId.value = id
  detailLoading.value = true
  try {
    const snapshot = await apiFetch<MetricSnapshot>(`/api/metric-snapshots/${encodeURIComponent(id)}`)
    selectedSnapshot.value = snapshot
    const list = Object.values(snapshot.metrics || {}) as SnapshotValue[]
    selectedMetricId.value = list[0]?.metricId || ''
    if (!list.length) {
      history.value = null
    } else {
      await loadHistory(selectedMetricId.value)
    }
  } catch (e: any) {
    error.value = e?.message || t('加载失败')
    clearSelection()
  } finally {
    detailLoading.value = false
  }
}

async function loadHistory(metricId?: string) {
  const id = metricId || selectedMetricId.value
  if (!id) {
    history.value = null
    return
  }
  const request = ++historyRequest
  historyLoading.value = true
  try {
    const result = await apiFetch<History>(
      `/api/metric-snapshots/history?metricId=${encodeURIComponent(id)}&limit=300`,
    )
    if (request !== historyRequest) return
    history.value = result
  } catch {
    if (request !== historyRequest) return
    history.value = null
  } finally {
    if (request === historyRequest) historyLoading.value = false
  }
}

watch(projectFilter, () => {
  if (loading.value) return
  const list = filteredSnapshots.value
  if (list.some((entry) => entry.id === selectedId.value)) return
  if (list.length) void selectSnapshot(list[0].id)
  else clearSelection()
})

function openSaveDialog() {
  const project = projectFilter.value !== ALL_PROJECTS
    ? projectFilter.value
    : (allProjectNames.value[0] || '默认项目')
  saveForm.value = { project, asOf: todayInput(), name: '', note: '', allMetrics: true, metricIds: [] }
  saveError.value = ''
  saveDialog.value = true
}

function onSaveProjectChange() {
  saveForm.value.metricIds = []
}

async function saveSnapshot() {
  saveError.value = ''
  const project = saveForm.value.project || '默认项目'
  if (!saveForm.value.allMetrics && !saveForm.value.metricIds.length) {
    saveError.value = t('请至少选择一个要保存的度量值。')
    return
  }
  saving.value = true
  try {
    const created = await apiFetch<MetricSnapshot>('/api/metric-snapshots', {
      method: 'POST',
      body: JSON.stringify({
        project,
        asOf: saveForm.value.asOf || null,
        name: saveForm.value.name.trim() || null,
        note: saveForm.value.note.trim() || null,
        metricIds: saveForm.value.allMetrics ? [] : saveForm.value.metricIds,
      }),
    })
    saveDialog.value = false
    const errors = Object.values(created.metrics || {}).filter((value: any) => value.error).length
    notice.value = errors
      ? t('已保存快照「{name}」：{count} 个度量值，其中 {errors} 个计算失败。', {
        name: created.name, count: Object.keys(created.metrics || {}).length, errors,
      })
      : t('已保存快照「{name}」，包含 {count} 个度量值。', {
        name: created.name, count: Object.keys(created.metrics || {}).length,
      })
    await refreshSnapshots(created.id)
  } catch (e: any) {
    saveError.value = e?.message || t('保存失败')
  } finally {
    saving.value = false
  }
}

async function removeSnapshot(entry: MetricSnapshotEntry) {
  if (!confirm(t('删除指标快照「{name}」？快照里的历史数值将无法恢复。', { name: entry.name }))) return
  busyId.value = entry.id
  try {
    await apiFetch(`/api/metric-snapshots/${encodeURIComponent(entry.id)}`, { method: 'DELETE' })
    notice.value = t('已删除快照「{name}」。', { name: entry.name })
    await refreshSnapshots()
  } catch (e: any) {
    alert(e?.message || t('删除失败'))
  } finally {
    busyId.value = ''
  }
}

function askAi() {
  const snapshot = selectedSnapshot.value
  if (!snapshot) return
  const metricName = history.value?.metricName || snapshotMetrics.value.find((item) => item.metricId === selectedMetricId.value)?.name || ''
  const project = snapshot.project || '默认项目'
  const prompt = metricName
    ? t('请分析项目「{project}」的度量值「{metric}」在指标快照中的历史变化：先用具体数值、日期和快照名列出关键证据，再区分事实与可能原因，说明数据质量的限制，最后给出下一步验证建议。', { project, metric: metricName })
    : t('请分析项目「{project}」的指标快照历史，找出主要变化、异常或趋势，并给出下一步验证建议。', { project })
  void router.push({ path: '/agent', query: { project, prompt } })
}

// ------------------------------------------------------------ schedules

async function fetchSchedules() {
  schedules.value = await apiFetch<MetricSnapshotSchedule[]>('/api/metric-snapshot-schedules') || []
}

function resetScheduleForm() {
  const project = projectFilter.value !== ALL_PROJECTS
    ? projectFilter.value
    : (allProjectNames.value[0] || '默认项目')
  scheduleForm.value = {
    id: '', version: 0, name: '', project, allMetrics: true, metricIds: [],
    frequency: 'daily', dayOfWeek: 1, dayOfMonth: 1, time: '08:30', enabled: true,
  }
  scheduleError.value = ''
}

async function openScheduleDialog() {
  await fetchSchedules().catch(() => {})
  resetScheduleForm()
  scheduleDialog.value = true
}

function editSchedule(item: MetricSnapshotSchedule) {
  scheduleForm.value = {
    id: item.id,
    version: item.version || 0,
    name: item.name,
    project: item.project || '默认项目',
    allMetrics: !(item.metricIds || []).length,
    metricIds: [...(item.metricIds || [])],
    frequency: item.frequency || 'daily',
    dayOfWeek: item.dayOfWeek || 1,
    dayOfMonth: item.dayOfMonth || 1,
    time: item.time || '08:30',
    enabled: item.enabled !== false,
  }
  scheduleError.value = ''
}

async function saveSchedule() {
  scheduleError.value = ''
  if (!scheduleForm.value.name.trim()) {
    scheduleError.value = t('请填写定时快照名称')
    return
  }
  if (!scheduleForm.value.allMetrics && !scheduleForm.value.metricIds.length) {
    scheduleError.value = t('请至少选择一个要保存的度量值，或选择全部度量值。')
    return
  }
  savingSchedule.value = true
  try {
    const saved = await apiFetch<MetricSnapshotSchedule>('/api/metric-snapshot-schedules', {
      method: 'POST',
      body: JSON.stringify({
        id: scheduleForm.value.id || '',
        version: scheduleForm.value.id ? scheduleForm.value.version : 0,
        name: scheduleForm.value.name.trim(),
        project: scheduleForm.value.project || '默认项目',
        metricIds: scheduleForm.value.allMetrics ? [] : scheduleForm.value.metricIds,
        frequency: scheduleForm.value.frequency,
        dayOfWeek: scheduleForm.value.dayOfWeek,
        dayOfMonth: scheduleForm.value.dayOfMonth,
        time: scheduleForm.value.time,
        enabled: scheduleForm.value.enabled,
      }),
    })
    await fetchSchedules()
    resetScheduleForm()
    notice.value = t('已保存定时快照「{name}」。', { name: saved.name })
  } catch (e: any) {
    scheduleError.value = e?.message || t('保存失败')
  } finally {
    savingSchedule.value = false
  }
}

async function toggleSchedule(item: MetricSnapshotSchedule, enabled: boolean) {
  scheduleBusy.value = item.id
  try {
    const saved = await apiFetch<MetricSnapshotSchedule>(
      `/api/metric-snapshot-schedules/${encodeURIComponent(item.id)}/toggle`,
      { method: 'POST', body: JSON.stringify({ enabled }) },
    )
    Object.assign(item, saved)
    item.enabled = enabled
  } catch (e: any) {
    alert(e?.message || t('保存失败'))
  } finally {
    scheduleBusy.value = ''
  }
}

async function runScheduleNow(item: MetricSnapshotSchedule) {
  scheduleBusy.value = item.id
  notice.value = ''
  try {
    const result = await apiFetch<{ snapshotId?: string; snapshot?: MetricSnapshot }>(
      `/api/metric-snapshot-schedules/${encodeURIComponent(item.id)}/run`,
      { method: 'POST' },
    )
    notice.value = t('已生成快照「{name}」。', { name: result.snapshot?.name || item.name })
    await fetchSchedules()
    await fetchSnapshots()
    if (result.snapshotId && filteredSnapshots.value.some((entry) => entry.id === result.snapshotId)) {
      await selectSnapshot(result.snapshotId)
    }
  } catch (e: any) {
    alert(e?.message || t('运行失败'))
    await fetchSchedules().catch(() => {})
  } finally {
    scheduleBusy.value = ''
  }
}

async function removeSchedule(item: MetricSnapshotSchedule) {
  if (!confirm(t('删除定时快照「{name}」？已经保存的快照不会受影响。', { name: item.name }))) return
  try {
    await apiFetch(`/api/metric-snapshot-schedules/${encodeURIComponent(item.id)}`, { method: 'DELETE' })
    await fetchSchedules()
    if (scheduleForm.value.id === item.id) resetScheduleForm()
    notice.value = t('已删除定时快照「{name}」。', { name: item.name })
  } catch (e: any) {
    alert(e?.message || t('删除失败'))
  }
}

onMounted(() => load())
</script>

<style scoped>
.ms-layout {
  display: grid;
  grid-template-columns: 320px minmax(0, 1fr);
  gap: 16px;
  align-items: start;
}

@media (max-width: 960px) {
  .ms-layout {
    grid-template-columns: minmax(0, 1fr);
  }
}

.ms-list {
  overflow: hidden;
}

.ms-list-title {
  display: flex;
  align-items: center;
  justify-content: space-between;
  font-size: 15px;
  font-weight: 600;
  padding: 14px 16px 8px;
}

.ms-items {
  max-height: 70vh;
  overflow-y: auto;
  padding: 0 8px 8px;
}

.ms-item {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 6px;
  padding: 10px 10px 10px 12px;
  border-radius: 8px;
  cursor: pointer;
  border-left: 3px solid transparent;
  transition: background 0.15s ease, border-color 0.15s ease;
}

.ms-item:hover {
  background: var(--rs-primary-lighter);
}

.ms-item.active {
  background: var(--rs-primary-light);
  border-left-color: var(--rs-primary);
}

.ms-item-main {
  min-width: 0;
  flex: 1;
}

.ms-item-name {
  font-weight: 600;
  color: var(--rs-text-primary);
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.ms-item-meta {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 6px;
  margin-top: 4px;
}

.ms-date {
  font-size: 12px;
  font-variant-numeric: tabular-nums;
  color: var(--rs-primary-deep);
  font-weight: 600;
}

.ms-item-note {
  margin-top: 4px;
  font-size: 12px;
  color: var(--rs-text-regular);
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.ms-item-sub {
  margin-top: 3px;
  font-size: 12px;
  color: var(--rs-text-secondary);
}

.ms-empty {
  padding: 28px 16px;
}

.ms-detail {
  display: flex;
  flex-direction: column;
  gap: 16px;
  min-width: 0;
}

.ms-panel {
  padding: 16px;
}

.ms-panel-head {
  display: flex;
  justify-content: space-between;
  align-items: flex-start;
  gap: 12px;
  flex-wrap: wrap;
  margin-bottom: 10px;
}

.ms-panel-title {
  font-size: 16px;
  font-weight: 600;
  color: var(--rs-text-primary);
}

.ms-panel-sub {
  margin-top: 3px;
  font-size: 12px;
  color: var(--rs-text-secondary);
}

.ms-panel-note {
  margin-top: 5px;
  font-size: 13px;
  color: var(--rs-text-regular);
}

.ms-table-wrap {
  overflow-x: auto;
}

.ms-table {
  background: transparent;
}

.ms-metric-name {
  font-weight: 500;
}

.ms-value {
  font-variant-numeric: tabular-nums;
  font-weight: 600;
  color: var(--rs-text-primary);
}

.ms-error-text {
  color: rgb(var(--v-theme-error));
  font-size: 12px;
}

.ms-params {
  margin-top: 12px;
  padding-top: 10px;
  border-top: 1px solid var(--rs-border-lighter);
}

.ms-params .v-chip {
  margin-right: 4px;
}

.ms-history-head {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 12px;
  flex-wrap: wrap;
}

.ms-history-select {
  min-width: 220px;
  max-width: 320px;
}

.ms-warnings {
  font-size: 12px;
  line-height: 1.6;
}

.ms-stats {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 10px;
  margin-top: 14px;
}

@media (max-width: 1100px) {
  .ms-stats {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}

.ms-stat {
  padding: 10px 12px;
  border-radius: 8px;
  background: var(--rs-bg-light);
  border: 1px solid var(--rs-border-lighter);
  min-width: 0;
}

.ms-stat-label {
  font-size: 12px;
  color: var(--rs-text-secondary);
}

.ms-stat-value {
  margin-top: 3px;
  font-size: 16px;
  font-weight: 600;
  color: var(--rs-text-primary);
  font-variant-numeric: tabular-nums;
  overflow-wrap: anywhere;
}

.ms-stat-sub {
  font-size: 12px;
  font-weight: 500;
  margin-left: 3px;
}

.ms-stat-hint {
  margin-top: 3px;
  font-size: 12px;
  color: var(--rs-text-secondary);
  font-variant-numeric: tabular-nums;
}

.ms-up {
  color: #0f766e;
  font-weight: 600;
}

.ms-down {
  color: #c2410c;
  font-weight: 600;
}

.ms-chart {
  margin-top: 14px;
  padding: 8px 10px 2px;
  border: 1px solid var(--rs-border-lighter);
  border-radius: 8px;
  background: #fcfdfe;
}

.ms-chart svg {
  display: block;
  width: 100%;
  height: 140px;
  overflow: visible;
}

.ms-chart-grid {
  stroke: #e5edf1;
  stroke-width: 1;
  stroke-dasharray: 3 4;
}

.ms-chart-line {
  fill: none;
  stroke: var(--rs-primary);
  stroke-width: 2.2;
  stroke-linejoin: round;
  stroke-linecap: round;
}

.ms-chart-dot {
  fill: #ffffff;
  stroke: var(--rs-primary);
  stroke-width: 2;
}

.ms-chart-dot.last {
  fill: var(--rs-primary);
}

.ms-chart-axis {
  display: flex;
  justify-content: space-between;
  padding: 0 4px 4px;
  font-size: 11px;
  color: var(--rs-text-secondary);
  font-variant-numeric: tabular-nums;
}

.ms-empty-inline {
  padding: 18px 4px 6px;
  font-size: 13px;
  color: var(--rs-text-secondary);
}

.ms-detail-empty {
  min-height: 220px;
}

.ms-metric-picker {
  max-height: 220px;
  overflow-y: auto;
  padding: 8px 10px;
  border: 1px solid var(--rs-border-lighter);
  border-radius: 8px;
  background: var(--rs-bg-light);
}

.ms-schedule-dialog {
  max-height: 76vh;
  overflow-y: auto;
}

.ms-schedule-dialog .v-switch {
  flex: 0 0 auto;
}
</style>
