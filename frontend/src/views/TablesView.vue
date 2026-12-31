<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">{{ $t('表格') }}</h1>
        <p class="rs-page-subtitle">{{ $t('支持 SQL 模式与基础结构化配置（分组 / 排序 / 列等），复杂关联可使用 JSON 编辑。') }}</p>
      </div>
      <div class="rs-page-actions">
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load">{{ $t('刷新') }}</v-btn>
        <v-btn color="primary" prepend-icon="mdi-plus" @click="openNew">{{ $t('新增表格') }}</v-btn>
      </div>
    </div>

    <div class="rs-search-card">
      <div class="rs-search-row">
        <v-select
          v-model="projectFilter"
          :items="projectOptions" :item-title="projectFilterTitle"
          :label="$t('按项目筛选')"
          density="compact"
          variant="outlined"
          hide-details
          prepend-inner-icon="mdi-folder-outline"
          class="rs-filter-select"
          @update:model-value="onProjectChange"
        />
        <v-text-field
          v-model="keyword"
          :label="$t('搜索表格')"
          :placeholder="$t('名称、ID 或说明')"
          density="compact"
          variant="outlined"
          hide-details
          clearable
          prepend-inner-icon="mdi-magnify"
          class="rs-search-input"
        />
        <v-spacer />
        <span class="rs-count">{{ $t('共') }} <b>{{ filteredTables.length }}</b> {{ $t('个表格') }}</span>
      </div>
    </div>

    <v-card class="rs-list-card">
      <v-card-title class="rs-table-toolbar">
        <span>{{ $t('表格列表') }}</span>
        <v-btn size="small" color="primary" variant="flat" prepend-icon="mdi-plus" @click="openNew">{{ $t('新增表格') }}</v-btn>
      </v-card-title>
      <v-card-text>
        <v-progress-linear v-if="loading" indeterminate color="primary" rounded />
        <v-alert v-else-if="error" type="error" variant="tonal" class="ma-4">{{ error }}</v-alert>
        <div v-else-if="!filteredTables.length" class="rs-empty">
          <div class="rs-empty-icon">
            <v-icon icon="mdi-table-plus" size="30" />
          </div>
          <div class="rs-empty-title">{{ keyword || projectFilter !== '全部项目' ? $t('没有匹配的表格') : $t('还没有表格') }}</div>
          <div class="rs-empty-text">{{ $t('把常用的筛选、分组汇总或 SQL 结果保存成表格，即可在多个模板中重复引用。') }}</div>
          <v-btn class="mt-4" color="primary" prepend-icon="mdi-plus" @click="openNew">{{ $t('新增表格') }}</v-btn>
        </div>
        <v-table v-else>
          <thead>
            <tr>
              <th style="min-width: 250px">{{ $t('名称') }}</th>
              <th style="width: 160px">ID</th>
              <th style="width: 120px">{{ $t('项目') }}</th>
              <th style="width: 100px">{{ $t('类型') }}</th>
              <th style="min-width: 200px">{{ $t('说明') }}</th>
              <th style="width: 200px">{{ $t('操作') }}</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="t in filteredTables" :key="t.id">
              <td>
                <div class="rs-name-cell">
                  <div class="rs-file-icon purple">
                    <v-icon icon="mdi-table-large" size="18" />
                  </div>
                  <div style="min-width: 0">
                    <div class="name">{{ t.name }}</div>
                    <div class="sub">{{ t.groupBy ? $t('按 {field} 分组', { field: t.groupBy }) : t.sql ? $t('SQL 结果集') : $t('明细结果集') }}</div>
                  </div>
                </div>
              </td>
              <td><span class="rs-code">{{ t.id }}</span></td>
              <td>
                <v-chip size="x-small" variant="tonal" color="primary">{{ t.project || '默认项目' }}</v-chip>
              </td>
              <td>
                <v-chip size="small" variant="tonal" :color="tableTypeColor(t)">{{ tableType(t) }}</v-chip>
              </td>
              <td class="text-medium-emphasis">{{ t.description || $t('暂无') }}</td>
              <td>
                <div class="rs-row-actions">
                  <v-btn size="small" variant="text" prepend-icon="mdi-eye-outline" @click="preview(t)">{{ $t('预览') }}</v-btn>
                  <v-btn size="small" variant="text" prepend-icon="mdi-pencil-outline" @click="openEdit(t)">{{ $t('编辑') }}</v-btn>
                  <v-btn size="small" variant="text" icon="mdi-folder-outline" :title="$t('移动到文件夹')" @click="askFolder(t)" />
                  <v-btn size="small" variant="text" color="error" icon="mdi-delete-outline" @click="remove(t)" />
                </div>
              </td>
            </tr>
          </tbody>
        </v-table>
      </v-card-text>
    </v-card>

    <v-dialog v-model="previewOpen" max-width="1620">
      <v-card>
        <v-card-title>
          <div class="dialog-title-row">
            <div> {{ $t('表格预览') }} <div class="dialog-subtitle">{{ previewTitle }}</div>
            </div>
            <v-btn variant="text" icon="mdi-close" size="small" @click="previewOpen = false" />
          </div>
        </v-card-title>
        <v-card-text>
          <div v-if="previewParamDefs.length" class="preview-param-row">
            <div
              v-for="(parameter, index) in previewParamDefs"
              :key="parameter.id"
              class="preview-param-item"
              :class="{
                dragging: dragParamIndex === index,
                'drag-over': dragOverParamIndex === index && dragParamIndex !== null && dragParamIndex !== index,
              }"
              @dragover.prevent="onPreviewParamDragOver(index)"
              @dragleave="onPreviewParamDragLeave(index, $event)"
              @drop.prevent="dropPreviewParam(index, $event)"
            >
              <span
                class="preview-param-handle"
                draggable="true"
                role="button"
                tabindex="0"
                :title="$t('拖拽调整顺序')"
                :aria-label="$t('拖拽调整顺序')"
                @dragstart="startPreviewParamDrag(index, $event)"
                @dragend="endPreviewParamDrag"
                @keydown.up.prevent="movePreviewParam(index, -1)"
                @keydown.left.prevent="movePreviewParam(index, -1)"
                @keydown.down.prevent="movePreviewParam(index, 1)"
                @keydown.right.prevent="movePreviewParam(index, 1)"
              >
                <v-icon icon="mdi-drag-vertical" size="18" />
              </span>
              <v-switch
                v-if="parameter.type === 'bool'"
                :model-value="previewParams[parameter.name] === 'true'"
                :label="parameter.name"
                density="compact"
                hide-details
                color="primary"
                @update:model-value="(value) => setPreviewScalar(parameter, value ? 'true' : 'false')"
              />
              <v-select
                v-else-if="parameter.type === 'enum'"
                :model-value="previewEnumValue(parameter)"
                :items="enumOptions(parameter)"
                item-title="title"
                item-value="value"
                :multiple="!!parameter.multiple"
                chips
                closable-chips
                :label="$t('{name}（枚举）', { name: parameter.name })"
                density="compact"
                variant="outlined"
                hide-details
                style="max-width: 260px"
                @update:model-value="(value) => setPreviewEnum(parameter, value)"
              />
              <v-text-field
                v-else
                :model-value="previewFieldValue(parameter)"
                :label="parameter.optional ? $t('{name}（留空=全部）', { name: parameter.name }) : parameter.name"
                :type="previewFieldType(parameter)"
                density="compact"
                variant="outlined"
                hide-details
                style="max-width: 200px"
                @update:model-value="(value) => setPreviewScalar(parameter, value)"
              />
            </div>
            <v-btn size="small" variant="tonal" :loading="previewLoading" @click="reloadPreview">{{ $t('应用参数') }}</v-btn>
          </div>
          <v-progress-linear v-if="previewLoading" indeterminate color="primary" class="mb-4" />
          <v-alert v-else-if="previewError" type="error" variant="tonal">
            <div style="white-space: pre-wrap; word-break: break-word">{{ previewError }}</div>
          </v-alert>
          <div v-else-if="previewData">
            <div class="d-flex align-center justify-between flex-wrap ga-2 mb-3">
              <span class="rs-count"> {{ $t('共') }} <b>{{ previewData.totalRows ?? 0 }}</b> {{ $t('行，当前显示前') }} <b>{{ (previewData.rows || []).length }}</b> {{ $t('行') }} </span>
              <div class="d-flex ga-2 align-center">
                <v-btn size="small" variant="tonal" prepend-icon="mdi-family-tree" :loading="planLoading" @click="loadPlan">{{ $t('执行计划') }}</v-btn>
                <v-chip size="x-small" variant="tonal" color="primary">{{ (previewData.columns || []).length }} {{ $t('列') }}</v-chip>
              </div>
            </div>
            <v-alert v-if="previewPlan" type="info" variant="tonal" density="compact" class="mb-3">
              <div><b>{{ $t('执行模式') }}：</b>{{ planModeLabel(previewPlan.mode) }}</div>
              <div>{{ previewPlan.summary }}</div>
              <div v-if="previewPlan.sources && previewPlan.sources.length"><b>{{ $t('来源') }}：</b>{{ previewPlan.sources.join('、') }}</div>
              <ul v-if="previewPlan.notes && previewPlan.notes.length" style="margin: 4px 0 0; padding-left: 18px; font-size: 12px">
                <li v-for="(note, ni) in previewPlan.notes" :key="ni">{{ note }}</li>
              </ul>
              <pre v-if="previewPlan.sql" style="white-space: pre-wrap; word-break: break-word; font-size: 11px; margin: 6px 0 0">{{ previewPlan.sql }}</pre>
            </v-alert>
            <div class="preview-scroll">
              <v-table density="compact" class="preview-table">
                <thead>
                  <tr>
                    <th v-for="(c, i) in previewData.columns || []" :key="i">
                      {{ typeof c === 'object' && c ? c.name || c.columnName || JSON.stringify(c) : c }}
                    </th>
                  </tr>
                </thead>
                <tbody>
                  <tr
                    v-for="(row, ri) in previewData.displayRows || previewData.rows || []"
                    :key="ri"
                    :style="ri === previewData.summaryRowIndex ? 'font-weight:600;background:var(--rs-bg-light)' : ''"
                  >
                    <td v-for="(cell, ci) in row" :key="ci">{{ cell }}</td>
                  </tr>
                </tbody>
              </v-table>
            </div>
            <v-alert v-if="previewData.warnings && previewData.warnings.length" type="warning" variant="tonal" class="mt-3">
              <div v-for="(w, i) in previewData.warnings" :key="i" style="white-space: pre-wrap; word-break: break-word">{{ w }}</div>
            </v-alert>
          </div>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="outlined" prepend-icon="mdi-microsoft-excel" :loading="exporting" :disabled="!previewData || previewLoading || !!previewError" @click="exportPreview('xlsx')">{{ $t('导出 Excel') }}</v-btn>
          <v-btn variant="outlined" prepend-icon="mdi-file-delimited-outline" :loading="exporting" :disabled="!previewData || previewLoading || !!previewError" @click="exportPreview('csv')">{{ $t('导出 CSV') }}</v-btn>
          <v-btn variant="text" @click="previewOpen = false">{{ $t('关闭') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <v-dialog v-model="modalOpen" max-width="980" persistent scrollable>
      <v-card>
        <v-card-title>
          <div class="dialog-title-row">
            <div>
              {{ editing ? $t('编辑表格') : $t('新增表格') }}
              <div class="dialog-subtitle">{{ $t('配置明细、分组汇总或 SQL 结果集，保存后可在模板中引用。') }}</div>
            </div>
            <v-btn variant="text" icon="mdi-close" size="small" @click="modalOpen = false" />
          </div>
        </v-card-title>
        <v-card-text>
          <v-btn-toggle v-model="mode" mandatory divided density="compact" class="mb-4">
            <v-btn value="structured" prepend-icon="mdi-table-cog">{{ $t('结构化') }}</v-btn>
            <v-btn value="sql" prepend-icon="mdi-console">SQL</v-btn>
          </v-btn-toggle>

          <div class="rs-form-grid">
            <v-text-field v-model="form.name" :label="$t('名称')" class="mb-2" />
            <v-text-field v-model="form.id" :label="$t('ID（字母数字_-）')" :disabled="editing" placeholder="tbl_xxx" class="mb-2" />
            <v-select v-model="form.project" :items="projectChoices" :label="$t('所属项目')" density="compact" variant="outlined" hide-details class="mb-2" />
            <v-text-field v-model="form.description" :label="$t('说明（可选）')" class="mb-2" />
            <v-combobox
              v-model="form.numberFormat"
              :items="formatOptions"
              item-title="title"
              item-value="value"
              :return-object="false"
              :label="$t('数字列默认格式（可留空）')"
              placeholder="#,##0.##"
              density="compact"
              variant="outlined"
              hide-details
              clearable
              class="mb-2"
            />
          </div>

          <template v-if="mode === 'structured'">
            <div class="rs-form-grid">
              <v-select
                v-model="form.sourceKind"
                :items="sourceKindOptions"
                item-title="title"
                item-value="value"
                :label="$t('主来源类型')"
                class="mb-2"
                @update:model-value="onBaseSourceChange"
              />
              <v-select
                v-model="form.sourceId"
                :items="sourceOptions(form.sourceKind)"
                item-title="name"
                item-value="id"
                :label="$t('主来源')"
                class="mb-2"
                @update:model-value="onBaseSourceChange"
              />
              <v-text-field v-model="form.groupBy" :label="$t('分组字段（可选，留空为明细）')" class="mb-2" />
              <v-text-field v-model="form.orderBy" :label="$t('排序字段（可选）')" class="mb-2" />
              <v-text-field v-model.number="form.limit" :label="$t('限制行数（可选）')" type="number" class="mb-2" />
            </div>
            <v-checkbox v-model="form.descending" :label="$t('按排序字段倒序')" density="compact" hide-details class="mb-3" />

            <div class="rs-form-section">
              <div class="rs-form-section-title">{{ $t('列定义（可选）') }}</div>
              <div v-for="(col, idx) in form.columns" :key="idx" class="d-flex ga-2 mb-2 flex-wrap align-center">
                <v-text-field v-model="col.name" :label="$t('列名')" density="compact" variant="outlined" hide-details style="max-width: 140px" />
                <v-select
                  :model-value="col.kind"
                  :items="columnKindOptions"
                  item-title="title"
                  item-value="value"
                  :label="$t('类型')"
                  density="compact"
                  variant="outlined"
                  hide-details
                  style="max-width: 130px"
                  @update:model-value="(value) => onColumnKindChange(col, value)"
                />
                <v-text-field
                  v-if="col.kind === 'expression'"
                  v-model="col.expression"
                  :label="$t('表达式')"
                  :placeholder="$t('[合格数] / ifnull([总数], 1)')"
                  density="compact"
                  variant="outlined"
                  hide-details
                  class="flex-grow-1"
                  style="min-width: 220px"
                />
                <template v-else>
                  <v-text-field v-model="col.field" :label="$t('字段')" density="compact" variant="outlined" hide-details style="max-width: 140px" />
                  <v-select
                    v-if="col.kind === 'agg'"
                    v-model="col.agg"
                    :items="columnAggOptions"
                    item-title="title"
                    item-value="value"
                    :label="$t('聚合')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    style="max-width: 160px"
                  />
                </template>
                <v-combobox
                  v-model="col.format"
                  :items="formatOptions"
                  item-title="title"
                  item-value="value"
                  :return-object="false"
                  :label="$t('格式')"
                  density="compact"
                  variant="outlined"
                  hide-details
                  clearable
                  style="max-width: 190px"
                />
                <v-text-field
                  v-model.number="col.width"
                  type="number"
                  :label="$t('列宽(px)')"
                  density="compact"
                  variant="outlined"
                  hide-details
                  clearable
                  style="max-width: 110px"
                />
                <v-btn
                  size="small"
                  variant="text"
                  :icon="hasColorRule(col) ? 'mdi-palette' : 'mdi-palette-outline'"
                  :color="hasColorRule(col) ? 'deep-orange' : undefined"
                  :title="colorRuleLabel(col)"
                  @click="openColorRule(idx)"
                />
                <v-btn
                  size="small"
                  variant="text"
                  icon="mdi-arrow-up"
                  :title="$t('上移')"
                  :disabled="idx === 0"
                  @click="moveColumn(idx, -1)"
                />
                <v-btn
                  size="small"
                  variant="text"
                  icon="mdi-arrow-down"
                  :title="$t('下移')"
                  :disabled="idx === form.columns.length - 1"
                  @click="moveColumn(idx, 1)"
                />
                <v-btn size="small" variant="text" color="error" icon="mdi-delete-outline" @click="form.columns.splice(idx, 1)" />
              </div>
              <v-btn size="small" variant="outlined" prepend-icon="mdi-plus" @click="addColumn">{{ $t('添加列') }}</v-btn>
              <div class="text-caption rs-muted mt-1">{{ $t('列的先后顺序就是输出顺序，用每行的 ↑ / ↓ 调整（例如把「年网格」上移到「周被动」后面）。') }}</div>
              <div class="text-caption rs-muted mt-2"> {{ $t('格式留空时数字列使用表级默认（未设置则是') }} <code>#,##0.##</code>{{ $t('）；填') }} <code>0.##</code> {{ $t('或') }} <code>0</code> {{ $t('可去掉千分位，日期可填') }} <code>yyyy-MM-dd</code>。
              </div>
              <div class="text-caption rs-muted mt-1"> {{ $t('在 Word 模板的单元格标签后加') }} <code>color:</code> / <code>rank:</code> {{ $t('可条件着色， 例如') }} <code v-pre>{{t:表格.列名|rank:top3=red,bottom3=green}}</code>、
                <code v-pre>{{t:表格.列名|color:&gt;100=red,&lt;50=green|0.00}}</code>。
              </div>
              <div class="text-caption rs-muted mt-1"> {{ $t('类型选「表达式」可加计算列：用') }} <code>[列名]</code> {{ $t('引用本表已定义的列，支持') }} <code>+ - * / %</code> {{ $t('与数学') }} <code>abs / round / floor / ceil / sqrt / min / max</code>{{ $t('、 逻辑') }} <code>if / ifnull / coalesce / isnull / gt / lt / gte / lte / eq / neq</code>{{ $t('、 文本') }} <code>concat / len / trim / lower / upper / left / right / replace / substring / split_part / strpos / starts_with</code>{{ $t('、 日期') }} <code>today / now / year / month / day / last_day / date_trunc / date_add / date_sub / date_diff</code>{{ $t('。 例：') }}<code>date_diff([登记日期], today(), "day")</code>、<code>substring([工单号], 1, 4)</code>{{ $t('。 例：合格率（0 到 1 小数）') }}<code>[合格数] / ifnull([总数], 1)</code>{{ $t('，格式填') }} <code>0.00%</code>{{ $t('； 若想直接算成百分数（如 93.5），表达式后面') }} <code>* 100</code>{{ $t('、格式填') }} <code>0.0</code>。
              </div>
            </div>

            <div class="rs-form-section">
              <div class="rs-form-section-title">{{ $t('汇总行（可选）') }}</div>
              <v-checkbox
                v-model="form.summaryEnabled"
                :label="$t('在表格里加一行汇总（合计）')"
                density="compact"
                hide-details
                class="mb-2"
              />
              <template v-if="form.summaryEnabled">
                <div class="d-flex ga-2 flex-wrap align-center mb-2">
                  <v-select
                    v-model="form.summaryPosition"
                    :items="summaryPositionOptions"
                    item-title="title"
                    item-value="value"
                    :label="$t('位置')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    style="max-width: 130px"
                  />
                  <v-text-field
                    v-model="form.summaryLabel"
                    :label="$t('标签（如 合计）')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    style="max-width: 170px"
                  />
                  <v-select
                    v-model="form.summaryLabelColumn"
                    :items="columnNameOptions"
                    :label="$t('标签所在列')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    clearable
                    style="max-width: 180px"
                  />
                  <v-checkbox v-model="form.summaryBold" :label="$t('加粗')" density="compact" hide-details />
                </div>
                <div
                  v-for="(cell, idx) in form.summaryCells"
                  :key="'sum' + idx"
                  class="d-flex ga-2 flex-wrap align-center mb-2"
                >
                  <v-select
                    v-model="cell.name"
                    :items="columnNameOptions"
                    :label="$t('列')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    style="max-width: 180px"
                  />
                  <v-select
                    v-model="cell.agg"
                    :items="summaryAggOptions"
                    item-title="title"
                    item-value="value"
                    :label="$t('方式')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    style="max-width: 150px"
                  />
                  <v-text-field
                    v-if="cell.agg === 'expression'"
                    v-model="cell.expression"
                    :label="$t('表达式')"
                    :placeholder="$t('sum(&quot;合格数&quot;) / sum(&quot;送检数&quot;)')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="flex-grow-1"
                  />
                  <v-text-field
                    v-if="cell.agg === 'text'"
                    v-model="cell.text"
                    :label="$t('文本')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="flex-grow-1"
                  />
                  <v-btn
                    icon="mdi-delete-outline"
                    size="small"
                    variant="text"
                    color="error"
                    @click="form.summaryCells.splice(idx, 1)"
                  />
                </div>
                <v-btn size="small" variant="outlined" prepend-icon="mdi-plus" @click="addSummaryCell"> {{ $t('添加汇总列') }} </v-btn>
                <div class="text-caption rs-muted mt-2"> {{ $t('汇总行在排序和行数限制之后插入，不占数据行的名额；没有单独配置的数字列默认求和，') }} <strong>{{ $t('表达式列按同一表达式用各列的合计值重算') }}</strong>{{ $t('（例如合格率 = 合格数合计 / 总数合计， 而不是把每行的比率相加）。需要其它行为时，给该列单独选聚合方式 / 表达式 / 文本即可。') }} </div>
              </template>
            </div>

            <div class="rs-form-section">
              <div class="rs-form-section-title">{{ $t('关联（可选，可加多个）') }}</div>
              <div v-for="(join, idx) in form.joins" :key="idx" class="mb-3">
                <div class="d-flex ga-2 flex-wrap align-center mb-2">
                  <v-select
                    v-model="join.kind"
                    :items="sourceKindOptions"
                    item-title="title"
                    item-value="value"
                    :label="$t('类型')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    style="max-width: 110px"
                    @update:model-value="onJoinKindChange(join)"
                  />
                  <v-select
                    v-model="join.sourceId"
                    :items="sourceOptions(join.kind)"
                    item-title="name"
                    item-value="id"
                    :label="$t('关联来源')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="flex-grow-1"
                    @update:model-value="onJoinSourceChange(join)"
                  />
                  <v-text-field
                    v-model="join.alias"
                    :label="$t('别名（留空用来源 ID）')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    style="max-width: 160px"
                  />
                  <v-select
                    v-model="join.type"
                    :items="joinTypeOptions"
                    item-title="title"
                    item-value="value"
                    :label="$t('关联方式')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    style="max-width: 130px"
                  />
                  <v-btn icon="mdi-delete-outline" size="small" variant="text" color="error" @click="form.joins.splice(idx, 1)" />
                </div>
                <div class="d-flex ga-2 flex-wrap align-center">
                  <v-combobox
                    v-model="join.left"
                    :items="baseColumns"
                    :label="$t('主来源字段')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="flex-grow-1"
                  />
                  <span class="text-caption rs-muted">=</span>
                  <v-combobox
                    v-model="join.right"
                    :items="join._columns || []"
                    :label="$t('关联来源字段')"
                    density="compact"
                    variant="outlined"
                    hide-details
                    class="flex-grow-1"
                  />
                </div>
              </div>
              <v-btn size="small" variant="outlined" prepend-icon="mdi-plus" @click="addJoin">{{ $t('添加关联') }}</v-btn>
              <div class="text-caption rs-muted mt-2"> {{ $t('主来源和关联来源都可以是') }}<strong>{{ $t('数据源') }}</strong>{{ $t('或已保存的') }}<strong>{{ $t('表格') }}</strong>{{ $t('；按字段等值连接。 内连接只保留两边都匹配的行，左连接保留主来源全部行。关联来源的键若不唯一，结果行会变多（预览会提示）。') }} </div>
            </div>
          </template>

          <template v-else>
            <div class="rs-form-section">
              <div class="rs-form-section-title">{{ $t('选择数据源（SQL 中可引用）') }}</div>
              <div class="text-caption rs-muted mb-2"> {{ $t('勾选后即可在 SQL 里按 ID 引用，例如') }} <code>SELECT * FROM "ds_devices"</code>。
              </div>
              <div class="d-flex flex-wrap ga-4">
                <v-checkbox
                  v-for="d in datasources"
                  :key="d.id"
                  v-model="form.sourceIds"
                  :value="d.id"
                  density="compact"
                  hide-details
                >
                  <template #label>
                    <span>{{ d.name }}</span>
                    <code class="text-caption ml-2 text-medium-emphasis">{{ d.id }}</code>
                  </template>
                </v-checkbox>
              </div>
            </div>
            <ParamPicker class="mb-2" :parameters="allParameters" :project="form.project" @insert="(token) => (form.sql = (form.sql || '') + token)" />
            <v-textarea
              v-model="form.sql"
              label="SQL"
              variant="outlined"
              rows="6"
              placeholder='SELECT ... FROM "ds_xxx" ...'
            />
          </template>

          <div class="rs-form-section">
            <div class="rs-form-section-title">{{ $t('快照对比（可选）') }}</div>
            <div class="rs-form-grid">
              <v-select
                v-model="form.compareMode"
                :items="compareModes"
                :label="$t('对比方式')"
                density="compact"
                variant="outlined"
                hide-details
                class="mb-2"
              />
              <v-text-field
                v-model="form.compareKey"
                :label="$t('对齐键（默认分组字段）')"
                density="compact"
                variant="outlined"
                hide-details
                class="mb-2"
              />
            </div>
            <div v-if="form.compareMode" class="d-flex ga-2 flex-wrap align-center">
              <v-text-field
                v-if="form.compareMode !== 'yoy'"
                v-model="form.compareSuffix"
                :label="$t('上一期列后缀')"
                density="compact"
                variant="outlined"
                hide-details
                style="max-width: 170px"
              />
              <v-text-field
                v-if="form.compareMode !== 'prev'"
                v-model="form.compareYoySuffix"
                :label="$t('同比列后缀')"
                density="compact"
                variant="outlined"
                hide-details
                style="max-width: 170px"
              />
              <v-checkbox
                v-model="form.compareAppendMissing"
                :label="$t('追加仅上期存在的行')"
                density="compact"
                hide-details
              />
            </div>
            <div v-if="form.compareMode" class="text-caption rs-muted mt-2"> {{ $t('生成时按对齐键读取最近一次快照中的同名表格，追加「_上期」/「_同比」列；变化量可用表达式列计算，例如') }} <code>[送检数] - [送检数_上期]</code>。
            </div>
          </div>

          <div class="mt-4 d-flex align-center gap-2 flex-wrap">
            <v-btn variant="outlined" prepend-icon="mdi-play-outline" :loading="draftPreviewLoading" @click="previewDraft"> {{ $t('预览当前草稿') }} </v-btn>
            <span class="text-caption rs-muted">{{ $t('预览仅显示前 50 行，不会保存。') }}</span>
          </div>
          <v-alert v-if="draftPreviewError" type="error" variant="tonal" class="mt-3">
            <div style="white-space: pre-wrap; word-break: break-word">{{ draftPreviewError }}</div>
          </v-alert>
          <div v-if="draftPreviewData" class="mt-3">
            <div class="rs-count mb-2"> {{ $t('草稿预览：前') }} <b>{{ (draftPreviewData.rows || []).length }}</b> {{ $t('行，共') }} <b>{{ draftPreviewData.totalRows ?? 0 }}</b> {{ $t('行') }} </div>
            <div style="overflow: auto; max-height: 320px">
              <v-table density="compact">
                <thead>
                  <tr>
                    <th v-for="(c, i) in draftPreviewData.columns || []" :key="i">
                      {{ typeof c === 'object' && c ? c.name || c.columnName || JSON.stringify(c) : c }}
                    </th>
                  </tr>
                </thead>
                <tbody>
                  <tr v-for="(row, ri) in draftPreviewData.displayRows || draftPreviewData.rows || []" :key="ri">
                    <td v-for="(cell, ci) in row" :key="ci">{{ cell }}</td>
                  </tr>
                </tbody>
              </v-table>
            </div>
            <v-alert
              v-if="draftPreviewData.warnings && draftPreviewData.warnings.length"
              type="warning"
              variant="tonal"
              class="mt-2"
            >
              <div v-for="(w, i) in draftPreviewData.warnings" :key="i" style="white-space: pre-wrap; word-break: break-word">{{ w }}</div>
            </v-alert>
          </div>

          <v-alert v-if="modalError" type="error" variant="tonal" class="mt-3">
            <div style="white-space: pre-wrap; word-break: break-word">{{ modalError }}</div>
          </v-alert>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="modalOpen = false">{{ $t('取消') }}</v-btn>
          <v-btn color="primary" :loading="saving" prepend-icon="mdi-content-save-outline" @click="save">{{ $t('保存') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <!-- 列的条件着色 -->
    <v-dialog v-model="colorOpen" max-width="520">
      <v-card>
        <v-card-title>{{ $t('条件着色 ·') }} {{ colorForm.columnName || $t('未命名列') }}</v-card-title>
        <v-card-text>
          <v-select
            v-model="colorForm.preset"
            :items="colorPresets"
            item-title="title"
            item-value="value"
            :label="$t('着色规则')"
            density="compact"
            variant="outlined"
            class="mb-3"
          />

          <div v-if="colorForm.preset === 'rank-top' || colorForm.preset === 'rank-bottom' || colorForm.preset === 'rank-both'" class="d-flex ga-2 align-center flex-wrap mb-3">
            <v-text-field
              v-model.number="colorForm.count"
              type="number"
              min="1"
              max="50"
              :label="$t('名次数量 N')"
              density="compact"
              variant="outlined"
              hide-details
              style="max-width: 140px"
            />
            <span class="text-caption rs-muted">{{ $t('例如 N=3 就是「前三名」') }}</span>
          </div>

          <div v-if="colorForm.preset === 'above' || colorForm.preset === 'below'" class="d-flex ga-2 align-center flex-wrap mb-3">
            <v-text-field
              v-model.number="colorForm.value"
              type="number"
              :label="colorForm.preset === 'above' ? $t('大于该值标红') : $t('小于该值标绿')"
              density="compact"
              variant="outlined"
              hide-details
              style="max-width: 200px"
            />
          </div>

          <div class="d-flex ga-2 flex-wrap mb-2">
            <v-select
              v-if="colorForm.preset !== 'none'"
              v-model="colorForm.color"
              :items="colorOptions"
              :label="$t('颜色')"
              density="compact"
              variant="outlined"
              hide-details
              style="max-width: 180px"
            >
              <template #selection="{ item }">
                <span class="rs-swatch" :style="{ background: '#' + (item.raw?.value || 'FF0000') }" />
                {{ item.raw?.title || item.title }}
              </template>
            </v-select>
            <v-select
              v-if="colorForm.preset === 'rank-both'"
              v-model="colorForm.secondColor"
              :items="colorOptions"
              :label="$t('后半段颜色')"
              density="compact"
              variant="outlined"
              hide-details
              style="max-width: 180px"
            >
              <template #selection="{ item }">
                <span class="rs-swatch" :style="{ background: '#' + (item.raw?.value || '00B050') }" />
                {{ item.raw?.title || item.title }}
              </template>
            </v-select>
          </div>

          <v-alert type="info" variant="tonal" density="compact" class="mt-3">
            {{ colorRuleHint }}
          </v-alert>
          <div class="text-caption rs-muted mt-2"> {{ $t('模板单元格里写的') }} <code>color:</code> / <code>rank:</code> {{ $t('会覆盖这里的同名规则； 两者不冲突时同时生效（例如列里设「前 3 名红」，标签里只管「低于 50 绿」）。') }} </div>
        </v-card-text>
        <v-card-actions>
          <v-btn v-if="colorForm.preset !== 'none'" variant="text" @click="clearColorRule">{{ $t('清除') }}</v-btn>
          <v-spacer />
          <v-btn variant="text" @click="colorOpen = false">{{ $t('取消') }}</v-btn>
          <v-btn color="primary" @click="applyColorRule">{{ $t('确定') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <FolderMoveDialog
      v-model="folderDialog"
      kind="table"
      :item="folderTarget"
      :folders="folderOptions"
      @moved="load"
    />
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { apiFetch } from '../lib/api'
import { projectFilterTitle, useProjectFilter } from '../lib/projectFilter'
import { foldersFor, inFolder, loadFolders, useFolderFilter } from '../lib/folders'
import FolderMoveDialog from '../components/FolderMoveDialog.vue'
import ParamPicker from '../components/ParamPicker.vue'
import { locale, t as tr } from '../i18n'
import { ALL_VALUE, dateParamHasTime, dateParamInputValue, normalizeAllSelection, normalizeDateParamInput, parameterOptionTitle, withAllOption } from '../lib/parameters'
import { collectDatasourceParameterRefs } from '../lib/datasourceParams'
import { dependentParameterNames, expandReferencedParameterNames, sortParametersForCascade } from '../lib/parameterDeps'
import { applyParameterOrder, loadParameterOrder, moveParameter, saveParameterOrder } from '../lib/paramOrder'

const loading = ref(true)
const error = ref('')
const tables = ref<any[]>([])
const allParameters = ref<any[]>([])
const resolvedParameterDefaults = ref<Record<string, string>>({})
const datasources = ref<any[]>([])
const { projectFilter, projectOptions, projectChoices, setProjectNames, onProjectChange } = useProjectFilter()
const { folderFilter } = useFolderFilter()

const folderDialog = ref(false)
const folderTarget = ref<any>(null)
const folderOptions = computed(() => foldersFor('table', projectFilter.value))

function askFolder(item: any) {
  folderTarget.value = item
  folderDialog.value = true
}
const keyword = ref('')

function tableType(t: any) {
  return t.sql ? 'SQL' : t.groupBy ? tr('分组') : tr('明细')
}

function tableTypeColor(t: any) {
  return t.sql ? 'blue' : t.groupBy ? 'orange' : 'teal'
}


const filteredTables = computed(() => {
  let items = tables.value
  if (projectFilter.value !== '全部项目') {
    items = items.filter((t) => (t.project || '默认项目') === projectFilter.value)
  }
  if (folderFilter.value && folderFilter.value !== '全部分组') {
    items = items.filter((t) => inFolder(t, folderFilter.value))
  }
  const query = keyword.value.trim().toLowerCase()
  if (query) {
    items = items.filter((t) =>
      [t.name, t.id, t.description, t.project].some((value) =>
        String(value || '').toLowerCase().includes(query),
      ),
    )
  }
  return items
})

const modalOpen = ref(false)
const editing = ref(false)
const editingVersion = ref(0)
const saving = ref(false)
const modalError = ref('')
const mode = ref<'structured' | 'sql'>('structured')

const compareModes = computed(() => [
  { title: tr('不对比'), value: '' },
  { title: tr('对比上一期'), value: 'prev' },
  { title: tr('对比去年同期'), value: 'yoy' },
  { title: tr('两者都对比'), value: 'both' },
])

// 数字/日期显示格式：可选常见写法，也可以直接输入（如 0.000、¥#,##0）。
const formatOptions = computed(() => [
  { title: tr('默认 #,##0.##'), value: '#,##0.##' },
  { title: tr('整数 #,##0'), value: '#,##0' },
  { title: tr('两位小数 #,##0.00'), value: '#,##0.00' },
  { title: tr('无千分位 0'), value: '0' },
  { title: tr('无千分位小数 0.##'), value: '0.##' },
  { title: tr('百分比 0.0%'), value: '0.0%' },
  { title: tr('百分比两位 0.00%'), value: '0.00%' },
  { title: 'yyyy-MM-dd', value: 'yyyy-MM-dd' },
  { title: tr('中文日期 yyyy年M月d日'), value: 'yyyy年M月d日' },
])
const draftPreviewLoading = ref(false)
const draftPreviewError = ref('')
const draftPreviewData = ref<any>(null)

const previewOpen = ref(false)
/// Table definition behind the current preview (saved or draft), used for export.
const previewTable = ref<any>(null)
const exporting = ref(false)
const previewLoading = ref(false)
const previewError = ref('')
const previewTitle = ref('')
const previewData = ref<any>(null)
const previewPlan = ref<any>(null)
const planLoading = ref(false)
const previewParamDefs = ref<any[]>([])
const previewParams = ref<Record<string, string>>({})
/// Parameter values that produced the preview currently on screen; export and plan reuse exactly
/// these so the downloaded file matches the displayed rows (even if a field was edited but not applied).
const previewAppliedParams = ref<Record<string, string>>({})
const previewOrderProject = ref('默认项目')
const dragParamIndex = ref<number | null>(null)
const dragOverParamIndex = ref<number | null>(null)
const PREVIEW_PARAM_ORDER_PREFIX = 'rs:preview-param-order:tables:'
const optionCache = new Map<string, string[]>()
const optionRequestSeq = new Map<string, number>()
let previewRequest = 0

const form = ref<any>({
  id: '',
  name: '',
  project: '默认项目',
  sourceId: '',
  sourceKind: 'datasource',
  groupBy: '',
  orderBy: '',
  descending: false,
  limit: null as number | null,
  columns: [] as any[],
  summaryEnabled: false,
  summaryPosition: 'bottom',
  summaryLabel: '合计',
  summaryLabelColumn: '',
  summaryBold: true,
  summaryCells: [] as any[],
  joins: [] as any[],
  sql: '',
  sourceIds: [] as string[],
  description: '',
  compareMode: '',
  compareKey: '',
  compareSuffix: '_上期',
  compareYoySuffix: '_同比',
  compareAppendMissing: true,
  numberFormat: '',
})
/// Columns of the base source, offered as the left side of a join.
const baseColumns = ref<string[]>([])

const columnKindOptions = computed(() => [
  { title: tr('明细列'), value: 'field' },
  { title: tr('聚合列'), value: 'agg' },
  { title: tr('表达式'), value: 'expression' },
])

const summaryPositionOptions = computed(() => [
  { title: tr('表末'), value: 'bottom' },
  { title: tr('表首'), value: 'top' },
])

/// Aggregate functions supported by TableEngine for grouped aggregate columns.
const AGGREGATE_FUNCTIONS = ['sum', 'count', 'countDistinct', 'avg', 'min', 'max', 'concat', 'concatDistinct', 'first', 'last'] as const

const columnAggOptions = computed(() => [
  { title: tr('求和'), value: 'sum' },
  { title: tr('计数'), value: 'count' },
  { title: tr('去重计数'), value: 'countDistinct' },
  { title: tr('平均值'), value: 'avg' },
  { title: tr('最小值'), value: 'min' },
  { title: tr('最大值'), value: 'max' },
  { title: tr('串接'), value: 'concat' },
  { title: tr('去重串接'), value: 'concatDistinct' },
  { title: tr('首条'), value: 'first' },
  { title: tr('末条'), value: 'last' },
])

function normalizeColumnAgg(value: unknown): string {
  const raw = String(value ?? '').trim()
  if (!raw) return 'sum'
  return AGGREGATE_FUNCTIONS.find((item) => item.toLowerCase() === raw.toLowerCase()) || 'sum'
}

function onColumnKindChange(column: any, value: unknown) {
  const next = String(value ?? '')
  column.kind = next === 'agg' || next === 'expression' ? next : 'field'
  column.agg = column.kind === 'agg' ? normalizeColumnAgg(column.agg) : ''
}

const summaryAggOptions = computed(() => [
  { title: tr('求和'), value: 'sum' },
  { title: tr('计数'), value: 'count' },
  { title: tr('去重计数'), value: 'countDistinct' },
  { title: tr('平均'), value: 'avg' },
  { title: tr('最小'), value: 'min' },
  { title: tr('最大'), value: 'max' },
  { title: tr('表达式'), value: 'expression' },
  { title: tr('文本'), value: 'text' },
  { title: tr('不汇总'), value: 'none' },
])

/// Output column names, offered by the summary-row editor.
const columnNameOptions = computed(() => {
  const names = (form.value.columns || [])
    .map((column: any) => (column?.name || '').trim())
    .filter(Boolean)
  const group = (form.value.groupBy || '').trim()
  if (group) names.unshift(group.slice(group.lastIndexOf('.') + 1))
  return Array.from(new Set(names))
})

function addSummaryCell() {
  form.value.summaryCells.push({ name: columnNameOptions.value[0] || '', agg: 'sum', expression: '', text: '' })
}

const sourceKindOptions = computed(() => [
  { title: tr('数据源'), value: 'datasource' },
  { title: tr('表格'), value: 'table' },
])

const joinTypeOptions = computed(() => [
  { title: tr('内连接'), value: 'inner' },
  { title: tr('左连接'), value: 'left' },
  { title: tr('右连接'), value: 'right' },
  { title: tr('全连接'), value: 'full' },
])

function sourceOptions(kind: string) {
  return kind === 'table' ? tables.value : datasources.value
}

function stripAlias(field: any): string {
  const text = String(field ?? '').trim()
  const dot = text.indexOf('.')
  return dot > 0 ? text.slice(dot + 1).trim() : text
}

/// Stored joins use "alias.field" pairs; the form edits one visible pair and keeps extras.
function toJoinRows(joins: any[]): any[] {
  return (joins || []).map((join: any) => {
    const pairs = Array.isArray(join?.on) ? join.on.filter((p: any) => p) : []
    const first = pairs[0] || {}
    return {
      kind: join?.kind === 'table' ? 'table' : 'datasource',
      sourceId: join?.sourceId || '',
      alias: join?.alias || '',
      type: join?.type || 'inner',
      left: stripAlias(first.left),
      right: stripAlias(first.right),
      extraOn: pairs.slice(1),
      _columns: [] as string[],
    }
  })
}

async function fetchColumns(kind: string, id: string): Promise<string[]> {
  if (!id) return []
  try {
    const res = await apiFetch<any>('/api/sources/columns', {
      method: 'POST',
      body: JSON.stringify({ kind, id }),
    })
    return (res.columns || []).map((c: any) => c.name).filter(Boolean)
  } catch {
    return []
  }
}

async function refreshBaseColumns() {
  baseColumns.value = await fetchColumns(form.value.sourceKind, form.value.sourceId)
}

async function refreshJoinColumns(join: any) {
  join._columns = await fetchColumns(join.kind, join.sourceId)
}

function addJoin() {
  form.value.joins.push({
    kind: 'datasource',
    sourceId: '',
    alias: '',
    type: 'left',
    left: '',
    right: '',
    extraOn: [],
    _columns: [],
  })
}

function onBaseSourceChange() {
  void refreshBaseColumns()
}

function onJoinKindChange(join: any) {
  join.sourceId = ''
  join._columns = []
  join.left = ''
  join.right = ''
}

function onJoinSourceChange(join: any) {
  if (!join.alias) join.alias = join.sourceId || ''
  void refreshJoinColumns(join)
}

async function load() {
  loading.value = true
  error.value = ''
  try {
    const s = await apiFetch<any>('/api/state')
    tables.value = s.tables || []
    datasources.value = s.datasources || []
    allParameters.value = s.parameters || []
    resolvedParameterDefaults.value = s.parameterDefaults || {}
    setProjectNames([
      ...(s.projects || []).map((project: any) => project?.name ?? project),
      ...(s.tables || []).map((table: any) => table.project || '默认项目'),
    ])
  } catch (e: any) {
    error.value = e?.message || tr('加载失败')
  } finally {
    loading.value = false
  }
  void loadFolders()
}

function openNew() {
  editing.value = false
  editingVersion.value = 0
  modalError.value = ''
  mode.value = 'structured'
  draftPreviewError.value = ''
  draftPreviewData.value = null
  form.value = {
    id: '',
    name: '',
    project: projectFilter.value !== '全部项目' ? projectFilter.value : '默认项目',
    sourceId: datasources.value[0]?.id || '',
    sourceKind: 'datasource',
    groupBy: '',
    orderBy: '',
    descending: false,
    limit: null,
    columns: [],
    summaryEnabled: false,
    summaryPosition: 'bottom',
    summaryLabel: '合计',
    summaryLabelColumn: '',
    summaryBold: true,
    summaryCells: [],
    joins: [],
    sql: '',
    sourceIds: [],
    description: '',
    compareMode: '',
    compareKey: '',
    compareSuffix: '_上期',
    compareYoySuffix: '_同比',
    compareAppendMissing: true,
    numberFormat: '',
  }
  baseColumns.value = []
  void refreshBaseColumns()
  modalOpen.value = true
}

function openEdit(t: any) {
  editing.value = true
  editingVersion.value = Number(t.version) || 0
  modalError.value = ''
  mode.value = t.sql ? 'sql' : 'structured'
  draftPreviewError.value = ''
  draftPreviewData.value = null
  form.value = {
    id: t.id || '',
    name: t.name || '',
    project: t.project || '默认项目',
    sourceId: t.sourceId || '',
    sourceKind: t.sourceKind === 'table' ? 'table' : 'datasource',
    groupBy: t.groupBy || '',
    orderBy: t.orderBy || '',
    descending: !!t.descending,
    limit: t.limit ?? null,
    columns: Array.isArray(t.columns)
      ? JSON.parse(JSON.stringify(t.columns)).map((column: any) => ({
          ...column,
          agg: column.kind === 'agg' ? normalizeColumnAgg(column.agg) : column.agg,
        }))
      : [],
    summaryEnabled: !!t.summaryRow,
    summaryPosition: t.summaryRow?.position === 'top' ? 'top' : 'bottom',
    summaryLabel: t.summaryRow?.label || '合计',
    summaryLabelColumn: t.summaryRow?.labelColumn || '',
    summaryBold: t.summaryRow?.style !== 'normal',
    summaryCells: Array.isArray(t.summaryRow?.columns)
      ? t.summaryRow.columns.map((cell: any) => ({
          name: cell.name || '',
          agg: cell.expression ? 'expression' : cell.text ? 'text' : (cell.agg || 'sum'),
          expression: cell.expression || '',
          text: cell.text || '',
        }))
      : [],
    joins: toJoinRows(Array.isArray(t.joins) ? JSON.parse(JSON.stringify(t.joins)) : []),
    sql: t.sql || '',
    sourceIds: Array.isArray(t.sourceIds) ? [...t.sourceIds] : [],
    description: t.description || '',
    compareMode: t.compareMode || '',
    compareKey: t.compareKey || '',
    compareSuffix: t.compareSuffix || '_上期',
    compareYoySuffix: t.compareYoySuffix || '_同比',
    compareAppendMissing: t.compareAppendMissing !== false,
    numberFormat: t.numberFormat || '',
  }
  baseColumns.value = []
  void refreshBaseColumns()
  for (const join of form.value.joins) void refreshJoinColumns(join)
  modalOpen.value = true
}

// ---------------------------------------------------------------- 列的条件着色

const colorOpen = ref(false)
const colorIndex = ref(-1)
const colorForm = ref({
  columnName: '',
  preset: 'none',
  count: 3,
  value: 0,
  color: 'FF0000',
  secondColor: '00B050',
})

const colorPresets = computed(() => [
  { title: tr('不设着色'), value: 'none' },
  { title: tr('前三名标红（排名前 N 名）'), value: 'rank-top' },
  { title: tr('后三名标绿（排名后 N 名）'), value: 'rank-bottom' },
  { title: tr('前 N 名红 + 后 N 名绿'), value: 'rank-both' },
  { title: tr('大于阈值标红'), value: 'above' },
  { title: tr('小于阈值标绿'), value: 'below' },
])

const colorOptions = computed(() => [
  { title: tr('红色'), value: 'FF0000' },
  { title: tr('绿色'), value: '00B050' },
  { title: tr('蓝色'), value: '0070C0' },
  { title: tr('橙色'), value: 'ED7D31' },
  { title: tr('黄色'), value: 'FFC000' },
  { title: tr('紫色'), value: '7030A0' },
  { title: tr('灰色'), value: '808080' },
  { title: tr('黑色'), value: '000000' },
])

const colorRuleHint = computed(() => {
  const form = colorForm.value
  const count = Math.max(1, Number(form.count) || 3)
  switch (form.preset) {
    case 'rank-top': return tr('本列数值最大的 {count} 行显示为所选颜色（并列一起算，汇总行不参与）。', { count })
    case 'rank-bottom': return tr('本列数值最小的 {count} 行显示为所选颜色（并列一起算，汇总行不参与）。', { count })
    case 'rank-both': return tr('前 {count} 名显示为主色，后 {count} 名显示为第二色。', { count })
    case 'above': return tr('数值大于 {value} 的单元格显示为所选颜色。', { value: form.value })
    case 'below': return tr('数值小于 {value} 的单元格显示为所选颜色。', { value: form.value })
    default: return tr('不配置时，模板里写的 color: / rank: 标签仍然生效。')
  }
})

function hasColorRule(column: any) {
  const preset = column?.colorRule?.preset
  return !!preset && preset !== 'none'
}

function colorRuleLabel(column: any) {
  const rule = column?.colorRule
  if (!rule || rule.preset === 'none') return tr('条件着色')
  const count = Math.max(1, Number(rule.count) || 3)
  if (rule.preset === 'rank-top') return tr('前 {count} 名标色（点击修改）', { count })
  if (rule.preset === 'rank-bottom') return tr('后 {count} 名标色（点击修改）', { count })
  if (rule.preset === 'rank-both') return tr('前 {first} / 后 {second} 名标色（点击修改）', { first: count, second: count })
  if (rule.preset === 'above') return tr('大于 {value} 标色（点击修改）', { value: rule.value })
  return tr('小于 {value} 标色（点击修改）', { value: rule.value })
}

function openColorRule(index: number) {
  const column = form.value.columns[index]
  if (!column) return
  const rule = column.colorRule || {}
  colorIndex.value = index
  colorForm.value = {
    columnName: column.name || '',
    preset: rule.preset || 'none',
    count: rule.count || 3,
    value: rule.value ?? 0,
    color: rule.color || 'FF0000',
    secondColor: rule.secondColor || '00B050',
  }
  colorOpen.value = true
}

function applyColorRule() {
  const column = form.value.columns[colorIndex.value]
  if (!column) return
  column.colorRule = colorForm.value.preset === 'none'
    ? null
    : {
        preset: colorForm.value.preset,
        count: Number(colorForm.value.count) || 3,
        value: Number(colorForm.value.value) || 0,
        color: colorForm.value.color,
        secondColor: colorForm.value.secondColor,
      }
  colorOpen.value = false
}

function clearColorRule() {
  const column = form.value.columns[colorIndex.value]
  if (column) column.colorRule = null
  colorOpen.value = false
}

function addColumn() {
  form.value.columns.push({
    name: '',
    kind: 'field',
    field: '',
    agg: '',
    expression: '',
    format: null,
    filters: [],
  })
}

/// Moves a column definition up (-1) or down (+1); output order follows the list order.
function moveColumn(index: number, delta: number) {
  const columns = form.value.columns
  const target = index + delta
  if (index < 0 || index >= columns.length || target < 0 || target >= columns.length) return
  const [column] = columns.splice(index, 1)
  columns.splice(target, 0, column)
}

function formatText(value: any): string | null {
  if (value === null || value === undefined) return null
  const text = typeof value === 'string' ? value : String(value?.value ?? value?.title ?? '')
  return text.trim() || null
}

function buildTablePayload() {
  const baseAlias = form.value.sourceId || ''
  const joins = (form.value.joins || [])
    .filter((join: any) => join && join.sourceId)
    .map((join: any) => {
      const alias = (join.alias || '').trim() || join.sourceId
      const on = [
        { left: `${baseAlias}.${join.left || ''}`, right: `${alias}.${join.right || ''}` },
        ...(Array.isArray(join.extraOn) ? join.extraOn : []),
      ]
      return {
        kind: join.kind === 'table' ? 'table' : 'datasource',
        sourceId: join.sourceId,
        alias,
        type: join.type || 'inner',
        on,
      }
    })
  return {
    id: editing.value ? form.value.id : form.value.id?.trim() || 'tbl_draft',
    version: editingVersion.value,
    name: form.value.name?.trim() || tr('草稿'),
    project: (form.value.project || '默认项目').trim(),
    description: form.value.description?.trim() || '',
    sourceId: form.value.sourceId || null,
    sourceKind: form.value.sourceKind === 'table' ? 'table' : 'datasource',
    summaryRow: form.value.summaryEnabled
      ? {
          position: form.value.summaryPosition === 'top' ? 'top' : 'bottom',
          label: (form.value.summaryLabel || '合计').trim() || '合计',
          labelColumn: (form.value.summaryLabelColumn || '').trim() || null,
          style: form.value.summaryBold === false ? 'normal' : 'bold',
          columns: (form.value.summaryCells || [])
            .filter((cell: any) => (cell?.name || '').trim())
            .map((cell: any) => ({
              name: cell.name.trim(),
              agg: cell.agg === 'expression' || cell.agg === 'text' || cell.agg === 'none' ? null : cell.agg || 'sum',
              expression: cell.agg === 'expression' ? (cell.expression || '').trim() || null : null,
              text: cell.agg === 'text' ? (cell.text || '').trim() || null : null,
            })),
        }
      : null,
    joins,
    groupBy: form.value.groupBy?.trim() || null,
    columns: (form.value.columns || []).map((c: any) => ({
      ...c,
      format: formatText(c.format),
      ...(c.kind === 'agg' ? { agg: normalizeColumnAgg(c.agg) } : {}),
    })),
    filters: [],
    orderBy: form.value.orderBy?.trim() || null,
    descending: !!form.value.descending,
    limit: form.value.limit ? Number(form.value.limit) : null,
    sql: mode.value === 'sql' ? form.value.sql?.trim() || null : null,
    sourceIds: mode.value === 'sql' ? form.value.sourceIds || [] : [],
    compareMode: form.value.compareMode || null,
    compareKey: form.value.compareKey?.trim() || null,
    compareSuffix: form.value.compareSuffix || '_上期',
    compareYoySuffix: form.value.compareYoySuffix || '_同比',
    compareAppendMissing: form.value.compareAppendMissing !== false,
    numberFormat: formatText(form.value.numberFormat),
  }
}

async function previewDraft() {
  draftPreviewError.value = ''
  draftPreviewData.value = null
  try {
    const payload = buildTablePayload()
    draftPreviewLoading.value = true
    const res = await apiFetch<any>('/api/tables/test', {
      method: 'POST',
      body: JSON.stringify({ table: payload, params: {} }),
    })
    draftPreviewData.value = res
  } catch (e: any) {
    draftPreviewError.value = e?.message || tr('预览失败')
  } finally {
    draftPreviewLoading.value = false
  }
}

async function save() {
  modalError.value = ''
  if (!form.value.name?.trim()) {
    modalError.value = tr('请填写名称')
    return
  }
  if (!editing.value && !/^[A-Za-z0-9_-]{1,64}$/.test(form.value.id || '')) {
    modalError.value = tr('ID 只能包含字母、数字、下划线和短横线')
    return
  }
  if (form.value.summaryEnabled) {
    for (let i = 0; i < (form.value.summaryCells || []).length; i += 1) {
      const cell = form.value.summaryCells[i]
      if (!(cell.name || '').trim()) {
        modalError.value = tr('第 {index} 个汇总列需要选择列', { index: i + 1 })
        return
      }
      if (cell.agg === 'expression' && !(cell.expression || '').trim()) {
        modalError.value = tr('第 {index} 个汇总列缺少表达式', { index: i + 1 })
        return
      }
    }
  }
  if (mode.value === 'structured') {
    if (!form.value.sourceId) {
      modalError.value = tr('请选择主来源')
      return
    }
    for (let i = 0; i < (form.value.joins || []).length; i += 1) {
      const join = form.value.joins[i]
      if (!join.sourceId) {
        modalError.value = tr('第 {index} 个关联需要选择来源', { index: i + 1 })
        return
      }
      if (!join.left || !join.right) {
        modalError.value = tr('第 {index} 个关联需要选择关联字段', { index: i + 1 })
        return
      }
    }
  }
  let payload: any
  try {
    payload = buildTablePayload()
  } catch (e: any) {
    modalError.value = e?.message || tr('校验失败')
    return
  }
  if (!editing.value) payload.id = form.value.id.trim()
  saving.value = true
  try {
    await apiFetch('/api/tables', { method: 'POST', body: JSON.stringify(payload) })
    modalOpen.value = false
    await load()
  } catch (e: any) {
    modalError.value = e?.message || tr('保存失败')
  } finally {
    saving.value = false
  }
}

async function exportPreview(format: 'xlsx' | 'csv') {
  if (!previewTable.value) {
    alert(tr('没有可导出的表格'))
    return
  }
  exporting.value = true
  try {
    const res = await fetch('/api/tables/export', {
      method: 'POST',
      credentials: 'include',
      headers: { 'Content-Type': 'application/json', 'Accept-Language': locale.value },
      body: JSON.stringify({ table: previewTable.value, params: { ...previewAppliedParams.value }, format }),
    })
    if (!res.ok) {
      let message = tr('导出失败: {status}', { status: res.status })
      try {
        const data = await res.json()
        if (data && data.error) message = data.error
      } catch {
        // keep the status message
      }
      throw new Error(message)
    }

    const disposition = res.headers.get('Content-Disposition') || ''
    const match = /filename\*=UTF-8''([^;]+)/i.exec(disposition) || /filename="?([^";]+)"?/i.exec(disposition)
    const name = match ? decodeURIComponent(match[1]) : `export.${format}`

    const blob = await res.blob()
    const href = URL.createObjectURL(blob)
    const link = document.createElement('a')
    link.href = href
    link.download = name
    document.body.appendChild(link)
    link.click()
    link.remove()
    setTimeout(() => URL.revokeObjectURL(href), 1000)
  } catch (e: any) {
    alert(e?.message || tr('导出失败'))
  } finally {
    exporting.value = false
  }
}

function planModeLabel(mode: string) {
  if (mode === 'source-sql') return tr('源库 SQL 下推')
  if (mode === 'parquet-extract') return tr('Parquet 列式抽取')
  return tr('内存回退')
}

/// Finds the project parameters a table uses: placeholders in the table definition itself
/// (SQL / expressions / filters), its datasources' SQL and parent chain, and nested table sources.
function collectTableParameterRefs(target: any): Set<string> {
  const out = new Set<string>()
  const seenTables = new Set<string>()
  const scanText = (value: string) => {
    const re = /\{\{\s*p\s*:\s*([^}|]+?)\s*\}\}/g
    let match: RegExpExecArray | null
    while ((match = re.exec(value))) {
      const name = String(match[1] || '').trim().toLowerCase()
      if (name) out.add(name)
    }
  }
  const scanObject = (value: any, depth = 0) => {
    if (depth > 8 || value === null || value === undefined) return
    if (typeof value === 'string') { scanText(value); return }
    if (Array.isArray(value)) { for (const item of value) scanObject(item, depth + 1); return }
    if (typeof value === 'object') { for (const item of Object.values(value)) scanObject(item, depth + 1) }
  }
  const findDatasource = (id: string) =>
    (datasources.value || []).find((item: any) => String(item?.id || '').trim().toLowerCase() === String(id || '').trim().toLowerCase())
  const findTable = (id: string) =>
    (tables.value || []).find((item: any) => String(item?.id || '').trim().toLowerCase() === String(id || '').trim().toLowerCase())

  const visitTable = (table: any) => {
    if (!table || typeof table !== 'object') return
    const id = String(table.id || '').trim().toLowerCase()
    if (id) {
      if (seenTables.has(id)) return
      seenTables.add(id)
    }
    scanObject(table)
    const dsIds = new Set<string>()
    if ((table.sourceKind || 'datasource') !== 'table' && table.sourceId) dsIds.add(String(table.sourceId))
    for (const sourceId of table.sourceIds || []) if (sourceId) dsIds.add(String(sourceId))
    for (const join of table.joins || []) {
      if ((join?.kind || 'datasource') !== 'table' && join?.sourceId) dsIds.add(String(join.sourceId))
    }
    for (const dsId of dsIds) {
      const ds = findDatasource(dsId)
      if (!ds) continue
      for (const name of collectDatasourceParameterRefs(ds, findDatasource)) out.add(name)
    }
    if ((table.sourceKind || '') === 'table' && table.sourceId) visitTable(findTable(table.sourceId))
    for (const join of table.joins || []) {
      if ((join?.kind || '') === 'table' && join?.sourceId) visitTable(findTable(join.sourceId))
    }
  }
  visitTable(target)
  return out
}

async function resolvePreviewOptions(names?: string[]) {
  const only = names && names.length ? new Set(names.map((name) => String(name).toLowerCase())) : null
  const targets = previewParamDefs.value.filter((parameter: any) =>
    parameter.type === 'enum' && parameter.optionsSource === 'datasource' &&
    (!only || only.has(String(parameter.name || '').toLowerCase())))
  if (!targets.length) return
  const encoded = encodeURIComponent(JSON.stringify(previewParams.value))
  await Promise.all(targets.map(async (parameter: any) => {
    const seq = (optionRequestSeq.get(parameter.id) || 0) + 1
    optionRequestSeq.set(parameter.id, seq)
    try {
      const res = await apiFetch<{ options: string[] }>(
        `/api/parameters/${encodeURIComponent(parameter.id)}/options?values=${encoded}`,
      )
      if (optionRequestSeq.get(parameter.id) !== seq) return
      parameter.options = res.options || []
      optionCache.set(parameter.id, parameter.options)
    } catch {
      if (optionRequestSeq.get(parameter.id) !== seq) return
      parameter.options = optionCache.get(parameter.id) || parameter.options || []
    }
  }))
}

function preparePreviewParams(project: string) {
  previewOrderProject.value = project || '默认项目'
  const usedNames = collectTableParameterRefs(previewTable.value)
  const expandedNames = expandReferencedParameterNames(allParameters.value || [], usedNames)
  previewParamDefs.value = sortParametersForCascade((allParameters.value || []).filter(
    (parameter: any) =>
      (parameter.project || '默认项目') === (project || '默认项目') &&
      expandedNames.has(String(parameter.name || '').trim().toLowerCase()),
  ))
  previewParams.value = {}
  for (const parameter of previewParamDefs.value) {
    if (parameter.type === 'bool') {
      previewParams.value[parameter.name] = parameter.defaultValue === 'true' ? 'true' : 'false'
      continue
    }
    if (parameter.type === 'date') {
      const resolved = resolvedParameterDefaults.value[String(parameter.id || '')]
      previewParams.value[parameter.name] = String(resolved ?? parameter.defaultValue ?? '').trim()
      continue
    }
    if (parameter.type === 'enum') {
      const def = String(parameter.defaultValue || '').trim() || ALL_VALUE
      if (parameter.multiple) {
        let values = [def]
        if (def.startsWith('[')) {
          try {
            const parsed = JSON.parse(def)
            values = Array.isArray(parsed) ? parsed.map(String).filter(Boolean) : [def]
          } catch {
            values = [def]
          }
        }
        previewParams.value[parameter.name] = JSON.stringify(values.length ? values : [ALL_VALUE])
      } else {
        previewParams.value[parameter.name] = def
      }
      continue
    }
    previewParams.value[parameter.name] = parameter.multiple
      ? JSON.stringify(parameter.defaultValue ? [parameter.defaultValue] : [])
      : (parameter.defaultValue || '')
  }
  applySavedPreviewParamOrder()
}

// ------------------------------------------------------------ preview parameter order

function previewParamOrderKey() {
  return PREVIEW_PARAM_ORDER_PREFIX + (previewOrderProject.value || '默认项目')
}

function applySavedPreviewParamOrder() {
  const order = loadParameterOrder(previewParamOrderKey())
  if (order.length) previewParamDefs.value = applyParameterOrder(previewParamDefs.value, order)
}

function persistPreviewParamOrder() {
  saveParameterOrder(previewParamOrderKey(), previewParamDefs.value.map((parameter: any) => String(parameter.name || '')))
}

function reorderPreviewParam(from: number, to: number) {
  const next = moveParameter(previewParamDefs.value, from, to)
  if (next === previewParamDefs.value) return
  previewParamDefs.value = next
  persistPreviewParamOrder()
}

function startPreviewParamDrag(index: number, event: DragEvent) {
  dragParamIndex.value = index
  dragOverParamIndex.value = index
  if (event.dataTransfer) {
    event.dataTransfer.effectAllowed = 'move'
    event.dataTransfer.setData('text/plain', String(index))
    const handle = event.currentTarget as HTMLElement | null
    if (handle?.parentElement && typeof event.dataTransfer.setDragImage === 'function') {
      event.dataTransfer.setDragImage(handle.parentElement, 14, 18)
    }
  }
}

function onPreviewParamDragOver(index: number) {
  if (dragParamIndex.value === null) return
  dragOverParamIndex.value = index
}

function onPreviewParamDragLeave(index: number, event?: DragEvent) {
  if (dragOverParamIndex.value !== index) return
  const next = event?.relatedTarget as Node | null
  const current = event?.currentTarget as HTMLElement | null
  if (next && current?.contains(next)) return
  dragOverParamIndex.value = null
}

function endPreviewParamDrag() {
  dragParamIndex.value = null
  dragOverParamIndex.value = null
}

function dropPreviewParam(index: number, event?: DragEvent) {
  const raw = dragParamIndex.value ?? Number(event?.dataTransfer?.getData('text/plain'))
  endPreviewParamDrag()
  if (!Number.isInteger(raw) || raw < 0 || raw === index) return
  reorderPreviewParam(raw, index)
}

function movePreviewParam(index: number, delta: number) {
  reorderPreviewParam(index, index + delta)
}

function previewEnumValue(parameter: any) {
  const raw = String(previewParams.value[parameter.name] ?? '').trim()
  if (!parameter.multiple) return raw || ALL_VALUE
  if (!raw || raw === ALL_VALUE) return [ALL_VALUE]
  try {
    const parsed = JSON.parse(raw)
    if (Array.isArray(parsed)) {
      const values = parsed.map((item: any) => String(item ?? '').trim()).filter(Boolean)
      return values.length ? values : [ALL_VALUE]
    }
  } catch {
    // fall through to a plain value
  }
  return [raw]
}

function setPreviewEnum(parameter: any, value: any) {
  if (Array.isArray(value)) {
    const previousRaw = previewEnumValue(parameter)
    const previous = Array.isArray(previousRaw) ? previousRaw : [String(previousRaw ?? '')]
    const next = normalizeAllSelection(value.map((item) => String(item ?? '')), previous)
    previewParams.value[parameter.name] = JSON.stringify(next)
  } else {
    previewParams.value[parameter.name] = String(value ?? '').trim() || ALL_VALUE
  }
  void cascadePreviewOptions(parameter.name)
}

function setPreviewScalar(parameter: any, value: unknown) {
  const text = parameter.type === 'date' ? normalizeDateParamInput(value) : String(value ?? '')
  previewParams.value[parameter.name] = text
  void cascadePreviewOptions(parameter.name)
}

function previewFieldType(parameter: any) {
  if (parameter.type === 'number') return 'number'
  if (parameter.type !== 'date') return 'text'
  return dateParamHasTime(previewParams.value[parameter.name]) ? 'datetime-local' : 'date'
}

function previewFieldValue(parameter: any) {
  const value = previewParams.value[parameter.name]
  return parameter.type === 'date' ? dateParamInputValue(value) : value
}

async function cascadePreviewOptions(changedName: string) {
  const dependents = dependentParameterNames(allParameters.value || [], changedName)
  if (!dependents.length) return
  const touched: string[] = []
  for (const dep of dependents) {
    const parameter = previewParamDefs.value.find(
      (item: any) => String(item.name || '').trim().toLowerCase() === dep,
    )
    if (!parameter) continue
    if (parameter.type === 'enum') {
      previewParams.value[parameter.name] = parameter.multiple ? JSON.stringify([ALL_VALUE]) : ALL_VALUE
    }
    touched.push(parameter.name)
  }
  if (!touched.length) return
  await resolvePreviewOptions(touched)
}

function enumOptions(parameter: any) {
  return withAllOption(parameter.options || []).map((option: string) => ({ title: parameterOptionTitle(option), value: option }))
}

async function reloadPreview() {
  if (!previewTable.value) return
  const request = ++previewRequest
  previewLoading.value = true
  previewError.value = ''
  previewPlan.value = null
  const applied = { ...previewParams.value }
  try {
    const res = await apiFetch<any>('/api/tables/test', {
      method: 'POST',
      body: JSON.stringify({ table: previewTable.value, params: applied }),
    })
    if (request !== previewRequest) return
    previewData.value = res
    previewAppliedParams.value = applied
  } catch (e: any) {
    if (request !== previewRequest) return
    previewError.value = e?.message || tr('预览失败')
  } finally {
    if (request === previewRequest) previewLoading.value = false
  }
}

async function preview(t: any) {
  previewTable.value = t
  previewTitle.value = t && typeof t === 'object' ? t.name || t.id || tr('表格') : String(t || tr('表格'))
  previewOpen.value = true
  previewError.value = ''
  previewData.value = null
  previewPlan.value = null
  previewAppliedParams.value = {}
  preparePreviewParams(t?.project || '默认项目')
  void resolvePreviewOptions()
  await reloadPreview()
}

async function loadPlan() {
  if (!previewTable.value) return
  planLoading.value = true
  try {
    previewPlan.value = await apiFetch<any>('/api/tables/plan', {
      method: 'POST',
      body: JSON.stringify({ table: previewTable.value, params: { ...previewAppliedParams.value } }),
    })
  } catch (e: any) {
    previewPlan.value = { mode: 'legacy-memory', summary: e?.message || tr('执行计划查询失败'), notes: [] }
  } finally {
    planLoading.value = false
  }
}

async function remove(t: any) {
  if (!confirm(tr('删除表格「{name}」？', { name: t.name }))) return
  try {
    await apiFetch(`/api/tables/${encodeURIComponent(t.id)}`, { method: 'DELETE' })
    await load()
  } catch (e: any) {
    alert(e?.message || tr('删除失败'))
  }
}

onMounted(load)
</script>

<style scoped>
.preview-scroll {
  overflow: auto;
  max-height: 62vh;
}

.preview-table {
  min-width: max-content;
}

.preview-table th,
.preview-table td {
  white-space: nowrap;
}

.rs-swatch {
  display: inline-block;
  width: 14px;
  height: 14px;
  border-radius: 3px;
  border: 1px solid rgba(var(--rs-black-rgb), 0.15);
  margin-right: 8px;
  vertical-align: -2px;
}

.preview-param-row {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px;
  margin-bottom: 12px;
}

.preview-param-item {
  display: inline-flex;
  align-items: center;
  gap: 2px;
  padding: 1px 4px 1px 2px;
  border: 1px dashed transparent;
  border-radius: 8px;
  transition: border-color 0.12s ease, background 0.12s ease, opacity 0.12s ease;
}

.preview-param-item.dragging {
  opacity: 0.4;
}

.preview-param-item.drag-over {
  border-color: var(--rs-primary);
  background: var(--rs-primary-lighter);
}

.preview-param-handle {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  flex: 0 0 auto;
  width: 22px;
  height: 36px;
  border-radius: 4px;
  color: var(--rs-text-secondary);
  cursor: grab;
  user-select: none;
}

.preview-param-handle:hover,
.preview-param-handle:focus-visible {
  color: var(--rs-primary);
  background: var(--rs-primary-light);
  outline: none;
}

.preview-param-handle:active {
  cursor: grabbing;
}
</style>
