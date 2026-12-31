<template>
  <div class="rs-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">{{ $t('数据源') }}</h1>
        <p class="rs-page-subtitle">{{ $t('管理 Excel、MySQL / PostgreSQL / SQLite 数据源，支持列选择、行筛选、SQL 片段、计算列与自定义 SQL 加工。') }}</p>
      </div>
      <div class="rs-page-actions">
        <v-btn v-if="auth.canManageDatasources && features.isEnabled('ui.datasource-batch-match', true)" variant="outlined" prepend-icon="mdi-folder-search-outline" @click="openBatchDialog">{{ $t('文件夹批量匹配') }}</v-btn>
        <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="loading" @click="load">{{ $t('刷新') }}</v-btn>
        <v-btn v-if="auth.canManageDatasources" color="primary" prepend-icon="mdi-plus" @click="openNew">{{ $t('新增数据源') }}</v-btn>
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
          :label="$t('搜索数据源')"
          :placeholder="$t('名称、ID、文件或表名')"
          density="compact"
          variant="outlined"
          hide-details
          clearable
          prepend-inner-icon="mdi-magnify"
          class="rs-search-input"
        />
        <v-spacer />
        <span class="rs-count">{{ $t('共') }} <b>{{ filteredDatasources.length }}</b> {{ $t('个数据源') }}</span>
      </div>
    </div>

    <v-alert
      v-if="batchNotice"
      :type="batchNoticeType"
      variant="tonal"
      dismissible
      class="mb-4"
      @click:close="batchNotice = ''"
    >
      {{ batchNotice }}
    </v-alert>

    <v-card class="rs-list-card">
      <v-card-title class="rs-table-toolbar">
        <span>{{ $t('数据源列表') }}</span>
        <v-btn v-if="auth.canManageDatasources" size="small" color="primary" variant="flat" prepend-icon="mdi-plus" @click="openNew">{{ $t('新增数据源') }}</v-btn>
      </v-card-title>
      <v-card-text>
        <v-progress-linear v-if="loading" indeterminate color="primary" rounded />
        <v-alert v-else-if="error" type="error" variant="tonal" class="ma-4">{{ error }}</v-alert>
        <div v-else-if="!filteredDatasources.length" class="rs-empty">
          <div class="rs-empty-icon">
            <v-icon icon="mdi-database-plus-outline" size="30" />
          </div>
          <div class="rs-empty-title">{{ keyword || projectFilter !== '全部项目' ? $t('没有匹配的数据源') : $t('还没有数据源') }}</div>
          <div class="rs-empty-text">{{ $t('上传 Excel，或连接 MySQL / SQLite 数据库，即可开始配置度量值。') }}</div>
          <v-btn v-if="auth.canManageDatasources" class="mt-4" color="primary" prepend-icon="mdi-plus" @click="openNew">{{ $t('新增数据源') }}</v-btn>
        </div>
        <v-table v-else>
          <thead>
            <tr>
              <th style="min-width: 230px">{{ $t('名称') }}</th>
              <th style="width: 100px">{{ $t('类型') }}</th>
              <th style="width: 120px">{{ $t('项目') }}</th>
              <th style="min-width: 250px">{{ $t('数据位置') }}</th>
              <th style="width: 150px">{{ $t('更新时间') }}</th>
              <th style="width: 210px">{{ $t('操作') }}</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="ds in filteredDatasources" :key="ds.id">
              <td>
                <div class="rs-name-cell">
                  <div class="rs-file-icon" :class="sourceTypeIconClass(ds)">
                    <v-icon :icon="sourceTypeIcon(ds)" size="18" />
                  </div>
                  <div style="min-width: 0">
                    <div class="name">{{ ds.name }}</div>
                    <div class="sub">
                      <span class="rs-code">{{ ds.id }}</span>
                    </div>
                  </div>
                </div>
              </td>
              <td>
                <v-chip size="x-small" variant="tonal" :color="sourceTypeColor(ds)">{{ sourceTypeLabel(ds) }}</v-chip>
              </td>
              <td>
                <v-chip size="x-small" variant="tonal" color="primary">{{ ds.project || '默认项目' }}</v-chip>
              </td>
              <td>
                <div class="rs-file-name" :title="sourceLocation(ds)">{{ sourceLocation(ds) }}</div>
                <div class="rs-file-sub" :title="sourceDetail(ds)">{{ sourceDetail(ds) }}</div>
              </td>
              <td class="text-medium-emphasis text-no-wrap">{{ formatDateTime(ds.updatedAt) }}</td>
              <td>
                <div class="rs-row-actions">
                  <v-btn size="small" variant="text" prepend-icon="mdi-eye-outline" @click="preview(ds)">{{ $t('预览') }}</v-btn>
                  <v-btn size="small" variant="text" prepend-icon="mdi-pencil-outline" @click="openEdit(ds)">{{ $t('编辑') }}</v-btn>
                  <v-menu location="bottom end" offset="4">
                    <template #activator="{ props }">
                      <v-btn v-bind="props" size="small" variant="text" icon="mdi-dots-horizontal" :title="$t('更多操作')" :aria-label="$t('更多操作')" />
                    </template>
                    <v-list density="compact" min-width="170">
                      <v-list-item prepend-icon="mdi-folder-outline" :title="$t('移动到文件夹')" @click="askFolder(ds)" />
                      <v-list-item prepend-icon="mdi-tag-outline" :title="$t('复制引用标签')" @click="copyTag(ds)" />
                      <v-divider class="my-1" />
                      <v-list-item
                        v-if="auth.canManageDatasources"
                        prepend-icon="mdi-delete-outline"
                        :title="$t('删除')"
                        base-color="error"
                        @click="remove(ds)"
                      />
                    </v-list>
                  </v-menu>
                </div>
              </td>
            </tr>
          </tbody>
        </v-table>
      </v-card-text>
    </v-card>

    <v-dialog v-model="batchDialogOpen" max-width="680">
      <v-card>
        <v-card-title>{{ $t('按文件夹批量匹配数据源') }}</v-card-title>
        <v-card-text>
          <div class="text-body-2 rs-muted mb-3">
            {{ $t('选择一个本地文件夹，系统会按每个 Excel 数据源的文件名匹配规则（留空时按数据源名称）自动匹配 .xlsx / .xlsm 文件并上传；命中多个文件时按相对路径排序，第 1 个作为主文件、其余作为合并文件，未命中的数据源保持不变。已有文件列表的命中数据源会在上传前确认替换。') }}
          </div>
          <v-select
            :model-value="batchProject"
            :items="projectChoices"
            :label="$t('项目')"
            density="compact"
            variant="outlined"
            hide-details
            class="mb-2"
            :disabled="batchUploading"
            @update:model-value="onBatchProjectChange"
          />
          <div class="text-caption rs-muted mb-3">
            {{ $t('可在下方逐个调整文件名规则：留空按数据源名称匹配；支持 *、?、{name}；含 / 的规则按所选文件夹内相对路径匹配（最外层文件夹名可省略），例如 去年/去年同期.xlsx。') }}
          </div>
          <div class="text-body-2 mb-2">{{ $t('将匹配以下 Excel 数据源（{count}）', { count: batchExcelSources.length }) }}</div>
          <div v-if="batchExcelSources.length" class="d-flex flex-column ga-2 mb-3">
            <div v-for="ds in batchExcelSources" :key="ds.id" class="mb-1">
              <div class="d-flex align-center ga-2 flex-wrap mb-1">
                <v-icon icon="mdi-microsoft-excel" size="16" color="teal" />
                <span class="text-body-2">{{ ds.name }}</span>
                <span class="text-caption rs-muted">{{ $t('当前 {count} 个文件', { count: (ds.extraFiles?.length || 0) + (ds.filePath ? 1 : 0) }) }}</span>
              </div>
              <v-text-field
                v-model="batchRules[ds.id]"
                :label="$t('文件名匹配规则（留空按名称匹配）')"
                :placeholder="batchRuleFallback(ds)"
                density="compact"
                variant="outlined"
                hide-details
                maxlength="300"
                :disabled="batchUploading"
              />
            </div>
          </div>
          <v-alert v-else type="info" variant="tonal" density="compact" class="mb-3">
            {{ $t('该项目还没有 Excel 数据源；请先新增 Excel 数据源并填写文件名匹配规则或名称。') }}
          </v-alert>
          <v-alert v-if="batchError" type="error" variant="tonal" density="compact" class="mb-2">{{ batchError }}</v-alert>
          <input ref="batchFolderInputRef" type="file" webkitdirectory multiple style="display: none" @change="onBatchFolderSelected" />
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" :disabled="batchUploading" @click="batchDialogOpen = false">{{ $t('取消') }}</v-btn>
          <v-btn
            color="primary"
            :loading="batchUploading"
            :disabled="!batchExcelSources.length"
            prepend-icon="mdi-folder-search-outline"
            @click="triggerBatchFolder"
          >{{ batchUploading ? $t('匹配上传中…') : $t('选择文件夹并开始匹配') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <!-- Edit/Create modal -->
    <v-dialog v-model="modalOpen" max-width="920" persistent scrollable>
      <v-card>
        <v-card-title>
          <div class="dialog-title-row">
            <div>
              {{ editing ? $t('编辑数据源') : $t('新增数据源') }}
              <div class="dialog-subtitle">{{ $t('配置 Excel 文件或数据库连接，以及可选的列、行过滤和 SQL 加工。') }}</div>
            </div>
            <v-btn variant="text" icon="mdi-close" size="small" @click="closeModal" />
          </div>
        </v-card-title>
        <v-card-text>
          <v-tabs v-model="editTab" class="mb-4" color="primary">
            <v-tab value="basic" prepend-icon="mdi-cog-outline">{{ $t('数据源设置') }}</v-tab>
            <v-tab value="sql" prepend-icon="mdi-console">{{ $t('二次加工 SQL') }}</v-tab>
          </v-tabs>
          <v-window v-model="editTab">
            <v-window-item value="basic">
              <div class="rs-form-grid">
                <v-select
                  v-model="form.type"
                  :items="typeOptions"
                  item-title="title"
                  item-value="value"
                  :label="$t('数据源类型')"
                  :disabled="editing && !auth.canManageDatasources"
                  class="mb-2"
                  @update:model-value="onTypeChange"
                />
                <v-select v-model="form.project" :items="projectChoices" :label="$t('所属项目')" density="compact" variant="outlined" hide-details class="mb-2" />
                <v-text-field v-model="form.name" :label="$t('名称')" class="mb-2" />
                <v-text-field
                  v-model="form.id"
                  :label="$t('ID（字母数字_-）')"
                  :disabled="editing"
                  placeholder="ds_xxx"
                  class="mb-2"
                />

                <div v-if="isDb && !isDerived && !isInline && auth.canManageDatasources" class="span-2 rs-form-section">
                  <div class="rs-form-section-title">{{ $t('数据库连接') }}</div>
                  <div class="d-flex ga-2 align-center flex-wrap">
                    <v-select
                      v-model="form.connectionId"
                      :items="connectionSelectOptions"
                      item-title="title"
                      item-value="value"
                      :label="$t('选择已保存的连接（可选）')"
                      variant="outlined"
                      density="comfortable"
                      hide-details
                      class="flex-grow-1"
                      @update:model-value="onConnectionChange"
                    />
                    <v-btn variant="outlined" prepend-icon="mdi-database-cog" @click="openConnections">{{ $t('管理连接') }}</v-btn>
                  </div>
                  <div class="text-caption rs-muted mt-1">
                    {{ $t('同一数据库只需配置一次，多个数据源可共用；留空则在本数据源内直接填写连接信息。') }}
                  </div>
                </div>

                <template v-if="form.type === 'excel'">
                  <v-text-field v-model.number="form.headerRow" :label="$t('表头行')" type="number" min="1" class="mb-2" />

                  <div class="span-2">
                    <v-text-field
                      v-model="form.filePattern"
                      :label="$t('文件名匹配规则（选文件夹时使用）')"
                      variant="outlined"
                      density="compact"
                      maxlength="300"
                      :hint="$t('支持 * 和 ? 通配符，多个规则用逗号分隔；{name} 代表数据源名称。不含通配符按文件名包含匹配；留空时用数据源名称匹配。只处理 .xlsx / .xlsm。')"
                      persistent-hint
                      class="mb-2"
                      :placeholder="$t('*巡检*.xlsx, *2026*明细.xlsm')"
                    />
                  </div>

                  <div class="span-2">
                    <div class="text-body-2 mb-1">{{ $t('文件路径（相对 data 目录或绝对路径）') }}</div>
                    <div class="d-flex ga-2 align-center flex-wrap">
                      <v-text-field
                        v-model="form.filePath"
                        variant="outlined"
                        density="comfortable"
                        hide-details
                        class="flex-grow-1"
                        :readonly="!auth.canManageDatasources"
                        :placeholder="$t('samples/巡检明细.xlsx')"
                      />
                      <input ref="fileInputRef" type="file" accept=".xlsx,.xlsm,.db,.sqlite,.sqlite3" style="display: none" @change="onFileSelected" />
                      <v-btn v-if="auth.canManageDatasources" variant="outlined" :loading="uploading" prepend-icon="mdi-upload" @click="triggerUpload">
                        {{ uploading ? $t('上传中…') : $t('上传 Excel') }}
                      </v-btn>
                      <input ref="folderInputRef" type="file" webkitdirectory multiple style="display: none" @change="onFolderSelected" />
                      <v-btn v-if="auth.canManageDatasources" variant="outlined" :loading="uploadingFolder" prepend-icon="mdi-folder-search-outline" @click="triggerFolderUpload">
                        {{ uploadingFolder ? $t('匹配上传中…') : $t('选择文件夹匹配上传') }}
                      </v-btn>
                    </div>
                  </div>

                  <div class="span-2">
                    <div class="text-body-2 mb-1">{{ $t('工作表') }}</div>
                    <div class="d-flex ga-2 align-center flex-wrap">
                      <v-select
                        v-if="sheets.length"
                        v-model="form.sheet"
                        :items="sheets"
                        :label="$t('选择工作表')"
                        variant="outlined"
                        density="comfortable"
                        hide-details
                        class="flex-grow-1"
                      />
                      <v-text-field
                        v-else
                        v-model="form.sheet"
                        variant="outlined"
                        density="comfortable"
                        hide-details
                        class="flex-grow-1"
                        placeholder="Sheet1"
                      />
                      <v-btn variant="outlined" prepend-icon="mdi-format-list-bulleted" :loading="loadingColumns" :disabled="isDerived" @click="loadColumns"> {{ $t('读取列') }} </v-btn>
                      <v-btn variant="outlined" prepend-icon="mdi-table-search" :loading="inspecting" :disabled="!form.filePath" @click="doInspect">
                        {{ inspecting ? $t('读取中…') : $t('读取工作表') }}
                      </v-btn>
                    </div>
                  </div>

                  <div class="span-2">
                    <div class="d-flex ga-3 align-center flex-wrap">
                      <v-text-field
                        v-model.number="form.dataStartRow"
                        :label="$t('数据起始行（可选）')"
                        type="number"
                        min="1"
                        density="compact"
                        variant="outlined"
                        hide-details
                        clearable
                        style="max-width: 200px"
                        :placeholder="$t('留空 = 表头下一行')"
                      />
                      <v-checkbox
                        v-model="form.stopAtTotalRow"
                        :label="$t('遇到合计/总计行时停止读取')"
                        density="compact"
                        hide-details
                      />
                    </div>
                    <div class="text-caption rs-muted mt-1"> {{ $t('合计行在数据') }}<strong>{{ $t('上方') }}</strong>{{ $t('时会自动跳过并继续读取；取消勾选则把合计行也当成数据行。') }} </div>
                    <v-text-field
                      v-if="form.stopAtTotalRow"
                      v-model="form.totalRowKeywordsText"
                      :label="$t('合计行关键词（逗号分隔，留空=合计/总计/小计）')"
                      :placeholder="$t('全公司合计,全区汇总')"
                      density="compact"
                      variant="outlined"
                      hide-details
                      class="mt-2"
                      :hint="$t('匹配数据区每行的前 4 个单元格：等于或以此开头即视为合计行；全角/半角空格会被忽略。')"
                      persistent-hint
                    />
                    <v-select
                      v-if="form.stopAtTotalRow"
                      v-model="form.totalRowAction"
                      :items="totalRowActionOptions"
                      item-title="title"
                      item-value="value"
                      :label="$t('数据中间出现合计行时')"
                      density="compact"
                      variant="outlined"
                      hide-details
                      style="max-width: 320px"
                      class="mt-2"
                    />
                  </div>

                  <div class="span-2">
                    <div class="text-body-2 mb-1">{{ $t('合并文件（可选，需与主文件架构相同）') }}</div>
                    <div class="d-flex ga-2 align-center flex-wrap mb-2">
                      <input
                        ref="extraFilesRef"
                        type="file"
                        accept=".xlsx,.xlsm"
                        multiple
                        style="display: none"
                        @change="onExtraFilesSelected"
                      />
                      <v-btn variant="outlined" prepend-icon="mdi-file-multiple" :loading="uploadingExtra" @click="triggerExtraUpload">
                        {{ uploadingExtra ? $t('上传中…') : $t('上传合并文件') }}
                      </v-btn>
                      <v-text-field
                        v-model="extraPathInput"
                        variant="outlined"
                        density="comfortable"
                        hide-details
                        class="flex-grow-1"
                        :placeholder="$t('或输入文件路径，回车添加')"
                        @keyup.enter="addExtraPath"
                      />
                      <v-btn variant="text" prepend-icon="mdi-plus" @click="addExtraPath">{{ $t('添加') }}</v-btn>
                    </div>
                    <div v-if="(form.extraFiles || []).length" class="d-flex flex-column ga-1">
                      <div v-for="(file, index) in form.extraFiles" :key="file" class="d-flex align-center ga-2">
                        <v-icon icon="mdi-microsoft-excel" size="16" color="teal" />
                        <span class="text-body-2 flex-grow-1 text-truncate">{{ file }}</span>
                        <v-btn icon="mdi-close" size="x-small" variant="text" @click="removeExtraFile(index)" />
                      </div>
                      <div class="text-caption text-medium-emphasis"> {{ $t('共') }} {{ (form.extraFiles || []).length + (form.filePath ? 1 : 0) }} {{ $t('个文件，按列名对齐后合并') }} </div>
                    </div>
                    <v-text-field
                      v-model="form.sourceFileNameColumn"
                      :label="$t('来源列名（可选）')"
                      class="mt-2"
                      density="comfortable"
                      :placeholder="$t('例如：来源文件')"
                      :hint="$t('填写后合并结果会多一列，记录每行来自哪个文件')"
                      persistent-hint
                    />
                  </div>
                </template>

                <template v-else-if="form.type === 'derived'">
                  <div class="span-2">
                    <div class="rs-form-section-title">{{ $t('依赖数据源（可多选）') }}</div>
                    <v-select
                      v-model="form.sourceIds"
                      :items="derivedSourceOptions"
                      item-title="title"
                      item-value="value"
                      :label="$t('作为输入的数据源')"
                      variant="outlined"
                      density="comfortable"
                      multiple
                      chips
                      closable-chips
                      hide-details
                      class="mb-2"
                    />
                    <div class="text-caption rs-muted"> {{ $t('写 SQL 时直接把这些数据源的 ID 当表名（加双引号），例如') }} <code>SELECT * FROM &quot;ds_devices&quot; WHERE &quot;月份&quot; = &apos;2026-10&apos;</code>{{ $t('。 SQL 在「二次加工 SQL」标签页填写；刷新数据时会先刷新依赖数据源，再执行这里的结果。') }} </div>
                  </div>
                </template>

                <template v-else-if="form.type === 'inline'">
                  <div class="span-2 mb-2">
                    <v-checkbox
                      v-model="form.inlineUseSql"
                      :label="$t('用 SQL 生成这张表（勾选后忽略下面的列和数据行）')"
                      density="compact"
                      hide-details
                    />
                    <div v-if="form.inlineUseSql" class="text-caption rs-muted mt-1"> {{ $t('和普通数据源一样支持多条语句（') }}<code>;</code> {{ $t('分隔），最后一条必须是') }} <code>SELECT</code> /
                      <code>WITH</code>{{ $t('；这里没有') }} <code>__raw</code>{{ $t('，也没有依赖表，就是一个独立的小查询。') }} </div>
                  </div>

                  <template v-if="form.inlineUseSql">
                    <v-textarea
                      v-model="form.customSql"
                      :label="$t('SQL 定义')"
                      variant="outlined"
                      rows="8"
                      class="span-2"
                      :placeholder="$t('SELECT \'2026-01\' AS 月份, 120 AS 数量 UNION ALL SELECT \'2026-02\', 135')"
                      :hint="$t('示例：SELECT ... UNION ALL SELECT ...，或 VALUES 列表；结果列名就是表头。')"
                      persistent-hint
                    />
                  </template>

                  <template v-else>
                    <div class="span-2 rs-form-section">
                      <div class="rs-form-section-title">{{ $t('列（表头）') }}</div>
                      <div
                        v-for="(col, idx) in form.inlineColumns"
                        :key="'ic' + idx"
                        class="d-flex ga-2 align-center mb-2 flex-wrap"
                      >
                        <v-text-field
                          v-model="col.name"
                          :label="$t('列名')"
                          density="compact"
                          variant="outlined"
                          hide-details
                          style="max-width: 220px"
                        />
                        <v-select
                          v-model="col.type"
                          :items="inlineTypeOptions"
                          item-title="title"
                          item-value="value"
                          :label="$t('类型')"
                          density="compact"
                          variant="outlined"
                          hide-details
                          style="max-width: 140px"
                        />
                        <v-btn
                          icon="mdi-delete-outline"
                          size="small"
                          variant="text"
                          color="error"
                          @click="removeInlineColumn(idx)"
                        />
                      </div>
                      <v-btn size="small" variant="outlined" prepend-icon="mdi-plus" @click="addInlineColumn"> {{ $t('添加列') }} </v-btn>
                    </div>

                    <div class="span-2 rs-form-section">
                      <div class="rs-form-section-title">{{ $t('数据行（') }}{{ form.inlineRows.length }} {{ $t('行）') }}</div>
                      <div style="overflow: auto; max-height: 340px">
                        <table class="inline-grid">
                          <thead>
                            <tr>
                              <th>#</th>
                              <th v-for="(col, ci) in form.inlineColumns" :key="'h' + ci">
                                {{ col.name || $t('列{n}', { n: ci + 1 }) }}
                              </th>
                              <th />
                            </tr>
                          </thead>
                          <tbody>
                            <tr v-for="(row, ri) in form.inlineRows" :key="'r' + ri">
                              <td class="text-caption rs-muted">{{ ri + 1 }}</td>
                              <td v-for="(_, ci) in form.inlineColumns" :key="'c' + ci">
                                <v-text-field
                                  v-model="row[ci]"
                                  density="compact"
                                  variant="plain"
                                  hide-details
                                  style="min-width: 120px"
                                />
                              </td>
                              <td>
                                <v-btn
                                  icon="mdi-delete-outline"
                                  size="x-small"
                                  variant="text"
                                  color="error"
                                  @click="form.inlineRows.splice(ri, 1)"
                                />
                              </td>
                            </tr>
                          </tbody>
                        </table>
                      </div>
                      <div class="d-flex ga-2 mt-2 flex-wrap align-center">
                        <v-btn size="small" variant="outlined" prepend-icon="mdi-plus" @click="addInlineRow"> {{ $t('添加行') }} </v-btn>
                        <v-btn size="small" variant="outlined" prepend-icon="mdi-content-paste" @click="importInlineText"> {{ $t('粘贴导入') }} </v-btn>
                        <v-btn size="small" variant="text" @click="form.inlineRows = []">{{ $t('清空行') }}</v-btn>
                      </div>
                      <v-textarea
                        v-model="inlineImportText"
                        :label="$t('粘贴表格文本（首行表头，Tab 或逗号分隔）')"
                        variant="outlined"
                        density="compact"
                        rows="3"
                        class="mt-2"
                        hide-details
                      />
                      <div class="text-caption rs-muted mt-2"> {{ $t('也可以先粘贴再点「粘贴导入」：自动识别列名和类型（数字 / 日期 / 文本），覆盖上面的列与数据行。') }} </div>
                    </div>
                  </template>
                </template>

                <template v-else>
                  <template v-if="!form.connectionId && auth.canManageDatasources">
                  <div v-if="form.type === 'sqlite'" class="span-2">
                    <div class="text-body-2 mb-1">{{ $t('SQLite 数据库文件（相对 data 目录或绝对路径）') }}</div>
                    <div class="d-flex ga-2 align-center flex-wrap">
                      <v-text-field
                        v-model="form.filePath"
                        variant="outlined"
                        density="comfortable"
                        hide-details
                        class="flex-grow-1"
                        placeholder="data/uploads/example.db"
                      />
                      <input ref="fileInputRef" type="file" accept=".xlsx,.xlsm,.db,.sqlite,.sqlite3" style="display: none" @change="onFileSelected" />
                      <v-btn variant="outlined" :loading="uploading" prepend-icon="mdi-upload" @click="triggerUpload">
                        {{ uploading ? $t('上传中…') : $t('上传 .db') }}
                      </v-btn>
                    </div>
                  </div>

                  <v-textarea
                    v-if="form.type === 'mysql' || form.type === 'postgres'"
                    v-model="form.connectionString"
                    :label="form.type === 'postgres' ? $t('PostgreSQL 连接字符串') : $t('MySQL 连接字符串')"
                    class="span-2 mb-2"
                    rows="2"
                    :placeholder="form.type === 'postgres'
                      ? 'Host=127.0.0.1;Port=5432;Database=mydb;Username=report;Password=***'
                      : 'Server=127.0.0.1;Port=3306;Database=mydb;User ID=root;Password=***;SslMode=None;AllowPublicKeyRetrieval=True'"
                    hide-details
                  />
                  <v-text-field
                    v-else
                    v-model="form.connectionString"
                    :label="$t('连接字符串（可选，高级）')"
                    class="span-2 mb-2"
                    :placeholder="$t('留空时使用上方数据库文件路径')"
                  />
                  </template>

                  <v-alert v-if="!auth.canManageDatasources" type="info" variant="tonal" density="compact" class="span-2 mb-2">
                    {{ $t('连接与数据文件由租户所有者维护；你可以调整列、行筛选、计算列与 SQL 加工。') }}
                  </v-alert>

                  <v-alert v-if="form.connectionId && selectedConnection" type="info" variant="tonal" density="compact" class="span-2 mb-2">
                    {{ $t('使用连接配置：{name}（{type}）', { name: selectedConnection.name, type: connectionTypeLabel(selectedConnection.type) }) }}
                  </v-alert>

                  <div class="span-2 rs-form-section">
                    <div class="rs-form-section-title">{{ $t('数据库查询') }}</div>
                    <div class="d-flex ga-2 align-center flex-wrap">
                      <v-combobox
                        v-model="form.table"
                        :items="dbTables"
                        :label="$t('表 / 视图')"
                        variant="outlined"
                        density="comfortable"
                        hide-details
                        class="flex-grow-1"
                        :placeholder="$t('选择或输入表名')"
                      />
                      <v-btn variant="outlined" prepend-icon="mdi-table-search" :loading="inspecting" @click="doInspect">
                        {{ inspecting ? $t('读取中…') : $t('读取表') }}
                      </v-btn>
                      <v-btn variant="outlined" prepend-icon="mdi-connection" :loading="testingConnection" @click="testConnection"> {{ $t('测试连接') }} </v-btn>
                    </div>
                    <div class="mt-3 mb-2">
                      <ParamPicker :parameters="allParameters" :project="form.project" @insert="(token) => (form.dbSql = (form.dbSql || '') + token)" />
                      <span class="text-caption rs-muted ml-2">{{ $t('插入已定义的参数（下拉选择），也可以手写') }} <code v-pre>{{p:名称}}</code>。</span>
                    </div>
                    <v-textarea
                      v-model="form.dbSql"
                      :label="$t('查询 SQL（可选，填写后忽略表名）')"
                      variant="outlined"
                      density="comfortable"
                      rows="4"
                      placeholder="SELECT * FROM my_table WHERE status = 'active'"
                      :hint="$t('只允许单条 SELECT / WITH 查询；支持参数占位符，读取、读取列与下推时都会按参数类型替换。')"
                      persistent-hint
                    />
                    <v-text-field
                      v-model.number="form.maxRows"
                      :label="$t('读取行数上限（可选）')"
                      type="number"
                      min="1"
                      class="mt-3"
                      :hint="$t('留空表示读取全部行；数据量较大时建议设置上限。')"
                      persistent-hint
                    />
                    <v-text-field
                      v-if="isDb && !isDerived"
                      v-model="form.incrementalColumn"
                      :label="$t('增量分区列（可选，仅追加）')"
                      class="mt-3"
                      :hint="$t('按该列最大值计算水位，后续只抽取更大的值并追加 Parquet 分区；不识别更新与删除，需使用单调递增的 id 或时间列。')"
                      persistent-hint
                    />
                    <v-alert type="info" variant="tonal" density="compact" class="mt-3"> {{ $t('连接字符串会保存在当前租户配置中，建议为报表使用只读数据库账号。') }} </v-alert>
                    <v-alert v-if="modalInfo" type="success" variant="tonal" density="compact" class="mt-3">
                      {{ modalInfo }}
                    </v-alert>
                  </div>

                  <div class="span-2 rs-form-section">
                    <div class="rs-form-section-title">{{ $t('下推（可选）') }}</div>
                    <v-alert type="info" variant="tonal" density="compact" class="mb-3"> {{ $t('行筛选条件会自动下推成数据库的') }} <code>WHERE</code>{{ $t('，只把符合条件的行读回来；参数会按类型替换，带参数的 LIKE 也会下推；无法安全翻译的条件（如数字列 contains、未知列名）仍会在读取后过滤。') }} </v-alert>
                    <div class="text-caption rs-muted mb-2"> {{ $t('预聚合：勾选分组字段并添加聚合列后，数据库直接返回汇总行（') }}<code>GROUP BY</code>{{ $t('）， 百万行明细不会全部读进内存。开启后下游度量值请用') }} <b>sum</b> {{ $t('汇总这些列，') }} <b>{{ $t('不要用 count') }}</b>{{ $t('（count 会变成分组数）。') }} </div>
                    <v-select
                      v-model="form.groupBy"
                      :items="groupByOptions"
                      :label="$t('分组字段')"
                      multiple
                      chips
                      density="comfortable"
                      variant="outlined"
                      hide-details
                      class="mb-2"
                    />
                    <div
                      v-for="(agg, idx) in form.aggregates"
                      :key="idx"
                      class="d-flex ga-2 align-center flex-wrap mb-2"
                    >
                      <v-select
                        v-model="agg.function"
                        :items="aggregateFunctions"
                        item-title="title"
                        item-value="value"
                        :label="$t('聚合')"
                        style="max-width: 120px"
                        density="compact"
                        variant="outlined"
                        hide-details
                      />
                      <v-select
                        v-model="agg.field"
                        :items="aggregateFieldOptions"
                        :label="$t('字段')"
                        style="max-width: 200px"
                        density="compact"
                        variant="outlined"
                        hide-details
                      />
                      <v-text-field
                        v-model="agg.alias"
                        :label="$t('输出列名')"
                        :placeholder="$t('如 数量合计')"
                        style="max-width: 200px"
                        density="compact"
                        variant="outlined"
                        hide-details
                      />
                      <v-btn
                        icon="mdi-delete-outline"
                        size="small"
                        variant="text"
                        color="error"
                        @click="form.aggregates.splice(idx, 1)"
                      />
                    </div>
                    <v-btn
                      size="small"
                      variant="outlined"
                      prepend-icon="mdi-plus"
                      @click="form.aggregates.push({ function: 'sum', field: '', alias: '' })"
                    > {{ $t('添加聚合列') }} </v-btn>
                  </div>
                </template>

                <v-text-field v-model="form.description" :label="$t('说明（可选）')" class="span-2 mb-3" />

                <div class="span-2">
                  <div class="rs-form-section-title">{{ $t('② 列类型与显示') }}</div>
                  <div class="d-flex ga-2 align-center flex-wrap mb-2">
                    <v-btn size="small" variant="outlined" prepend-icon="mdi-refresh" :loading="loadingColumns" @click="loadColumns"> {{ $t('读取列') }} </v-btn>
                    <v-btn size="small" variant="text" @click="showAllColumns">{{ $t('全部显示') }}</v-btn>
                    <span class="text-caption rs-muted"> {{ $t('勾选 = 显示该列；类型按列修改，保存后生效。读取列只读原始列，计算列在类型确定后才计算。') }} </span>
                  </div>
                  <div v-if="columnRows.length" class="column-type-list">
                    <div v-for="row in columnRows" :key="row.name" class="column-type-card">
                      <div class="column-type-name" :title="row.name">{{ row.name }}</div>
                      <div class="column-type-controls">
                        <v-select
                          class="column-type-select"
                          :model-value="form.typeOverrides?.[row.name] || ''"
                          :items="typeOverrideOptions"
                          item-title="title"
                          item-value="value"
                          density="compact"
                          variant="outlined"
                          hide-details
                          @update:model-value="(value) => setTypeOverride(row.name, value)"
                        />
                        <v-checkbox
                          class="column-type-check"
                          :model-value="isColumnVisible(row.name)"
                          density="compact"
                          hide-details
                          color="primary"
                          :title="$t('显示该列')"
                          @update:model-value="() => toggleColumn(row.name)"
                        />
                      </div>
                    </div>
                  </div>
                  <div v-else class="text-caption rs-muted">{{ $t('还没有列信息，先点「读取列」。') }}</div>

                  <div class="rs-form-section-title">{{ $t('③ 计算列（可选）') }}</div>
                  <div class="text-caption rs-muted mb-2"> {{ $t('在内存里按表达式增加一列（DuckDB 语法），用的是上面修改后的列类型；勾选表示显示该列。') }} </div>
                  <div v-for="(col, idx) in form.computedColumns" :key="idx" class="d-flex ga-2 mb-2 align-center flex-wrap">
                    <v-text-field v-model="col.name" :label="$t('列名')" density="compact" variant="outlined" hide-details style="max-width: 170px" />
                    <v-text-field v-model="col.expression" :label="$t('表达式（DuckDB）')" density="compact" variant="outlined" hide-details class="flex-grow-1" :placeholder="$t('CAST(&quot;登记时间&quot; AS DATE)')" />
                    <v-text-field v-model="col.format" :label="$t('格式（可选）')" density="compact" variant="outlined" hide-details style="max-width: 150px" placeholder="yyyy-MM-dd" />
                    <v-checkbox
                      :model-value="isColumnVisible(col.name)"
                      density="compact"
                      hide-details
                      color="primary"
                      :title="$t('显示该列')"
                      @update:model-value="() => toggleColumn(col.name)"
                    />
                    <v-btn icon="mdi-delete-outline" size="small" variant="text" color="error" @click="form.computedColumns.splice(idx, 1)" />
                  </div>
                  <v-btn size="small" variant="outlined" prepend-icon="mdi-plus" @click="form.computedColumns.push({ name: '', expression: '', format: '' })"> {{ $t('添加计算列') }} </v-btn>
                </div>

                <template v-if="!isDerived">

                <div class="span-2">
                  <div class="rs-form-section-title">{{ $t('行筛选条件（可选）') }}</div>
                  <div v-for="(flt, idx) in form.filters" :key="idx" class="d-flex ga-2 mb-2 align-center flex-wrap">
                    <v-combobox
                      v-model="flt.field"
                      :items="sourceColumns"
                      :label="$t('字段')"
                      variant="outlined"
                      density="compact"
                      hide-details
                      style="max-width: 190px"
                    />
                    <v-select
                      v-model="flt.operator"
                      :items="['=', '!=', '>', '>=', '<', '<=', 'contains', 'notcontains', 'startswith', 'isnull', 'notnull', 'in', 'notin']"
                      :label="$t('操作符')"
                      variant="outlined"
                      density="compact"
                      hide-details
                      style="max-width: 150px"
                    />
                    <v-text-field
                      v-model="flt.value"
                      :label="$t('值')"
                      variant="outlined"
                      density="compact"
                      hide-details
                      style="max-width: 190px"
                      :disabled="flt.operator === 'isnull' || flt.operator === 'notnull'"
                    />
                    <v-btn size="small" variant="text" color="error" icon="mdi-delete-outline" @click="form.filters.splice(idx, 1)" />
                  </div>
                  <v-btn
                    size="small"
                    variant="outlined"
                    prepend-icon="mdi-plus"
                    @click="form.filters.push({ field: '', operator: '=', value: '' })"
                  > {{ $t('添加条件') }} </v-btn>
                </div>

                <div v-if="auth.canManageTenant" class="span-2">
                  <div class="rs-form-section-title">{{ $t('行级安全（按角色过滤行，可选）') }}</div>
                  <div class="text-caption rs-muted mb-2"> {{ $t('每个规则是一段 SQL 条件（DuckDB 语法），只对所选角色生效；角色留空表示对所有人生效。 角色来自「租户成员 → 角色」。自定义角色是') }}<b>{{ $t('默认拒绝') }}</b>{{ $t('的：没有规则放行的数据源看不到任何行。 使用 API Key 或以所有者/成员身份运行的定时任务属于系统身份，') }}<b>{{ $t('不会') }}</b>{{ $t('套用按角色的规则。') }} </div>
                  <div
                    v-for="(rule, idx) in form.rowSecurity"
                    :key="'rls' + idx"
                    class="d-flex ga-2 align-center flex-wrap mb-2"
                  >
                    <v-text-field
                      v-model="rule.name"
                      :label="$t('规则名')"
                      density="compact"
                      variant="outlined"
                      hide-details
                      style="max-width: 160px"
                    />
                    <v-select
                      v-model="rule.roles"
                      :items="roleOptions"
                      :label="$t('适用角色')"
                      multiple
                      chips
                      density="compact"
                      variant="outlined"
                      hide-details
                      style="max-width: 240px"
                      :hint="$t('留空 = 所有人')"
                    />
                    <v-text-field
                      v-model="rule.clause"
                      :label="$t('条件，例如：&quot;公司&quot; = \'浦东\'')"
                      density="compact"
                      variant="outlined"
                      hide-details
                      class="flex-grow-1"
                      style="min-width: 260px"
                    />
                    <v-btn
                      icon="mdi-delete-outline"
                      size="small"
                      variant="text"
                      color="error"
                      @click="form.rowSecurity.splice(idx, 1)"
                    />
                  </div>
                  <v-btn
                    size="small"
                    variant="outlined"
                    prepend-icon="mdi-plus"
                    @click="form.rowSecurity.push({ name: '', roles: [], clause: '' })"
                  > {{ $t('添加安全规则') }} </v-btn>
                </div>
                <div v-else class="span-2">
                  <div class="rs-form-section-title">{{ $t('行级安全') }}</div>
                  <div class="text-caption rs-muted"> {{ $t('行级安全规则由租户所有者（管理员）维护，当前角色只能查看数据，不能修改这些规则。') }} </div>
                </div>

                <div class="span-2">
                  <div class="rs-form-section-title">{{ $t('SQL 筛选（WHERE 片段，可选）') }}</div>
                  <ParamPicker class="mb-2" :parameters="allParameters" :project="form.project" @insert="(token) => (form.rowFilterSql = (form.rowFilterSql || '') + token)" />
                  <v-textarea
                    v-model="form.rowFilterSql"
                    :label="$t('SQL WHERE 片段')"
                    variant="outlined"
                    density="comfortable"
                    rows="2"
                    :hint="$t('在加载后的数据上执行，使用 DuckDB 语法')"
                    persistent-hint
                  />
                </div>
                </template>
              </div>
            </v-window-item>

            <v-window-item value="sql">
              <v-alert v-if="isDerived" type="info" variant="tonal" density="compact" class="mb-4"> {{ $t('SQL 直接跑在所选依赖数据源上：每个数据源的 ID 就是表名（加双引号），例如') }} <code>SELECT * FROM &quot;ds_devices&quot; WHERE ...</code>{{ $t('。 读取时会先刷新依赖数据源，再执行这里的 SQL。') }} </v-alert>
              <v-alert v-else type="info" variant="tonal" density="compact" class="mb-4">
                {{ isDb ? $t('在数据库查询结果加载后执行。') : $t('先在上方「数据源设置」中配置文件、工作表等读取参数。') }} {{ $t('此处 SQL 会在加载后的数据表') }} <code>__raw</code> {{ $t('上执行，例如') }} <code>SELECT * FROM __raw WHERE ...</code>。
              </v-alert>
              <v-alert type="info" variant="tonal" density="compact" class="mb-4"> {{ $t('可以写') }}<b>{{ $t('多条语句') }}</b>{{ $t('，用') }} <code>;</code> {{ $t('分隔：前面的语句可用') }} <code>CREATE TEMP TABLE 名 AS SELECT ...</code>、<code>CREATE OR REPLACE VIEW 名 AS SELECT ...</code>、
                <code>ALTER TABLE 名 ADD COLUMN ...</code>、<code>ALTER VIEW 名 RENAME TO ...</code>、
                <code>UPDATE ...</code>、<code>INSERT INTO ...</code> {{ $t('加工中间结果（中间表 / 视图只在本次读取的内存库里）；') }} <b>{{ $t('禁止') }} <code>DELETE</code> {{ $t('与') }} <code>DROP</code></b>{{ $t('；最后一条必须是') }} <code>SELECT</code> / <code>WITH</code> {{ $t('查询，它决定数据源的列和数据。') }} </v-alert>
              <div class="d-flex ga-2 align-center mb-2 flex-wrap">
                <ParamPicker :parameters="allParameters" :project="form.project" @insert="(token) => (form.customSql = (form.customSql || '') + token)" />
                <span class="text-caption rs-muted">{{ $t('插入已定义的参数（下拉选择），也可以手写') }} <code v-pre>{{p:名称}}</code>。</span>
              </div>
              <v-textarea
                v-model="form.customSql"
                :label="isDerived ? $t('派生 SQL（可多条，; 分隔）') : $t('自定义 SQL（可多条，; 分隔）')"
                variant="outlined"
                rows="12"
                :placeholder="isDerived ? 'SELECT * FROM &quot;ds_devices&quot; WHERE ...' : 'SELECT * FROM __raw WHERE ...'"
              />
              <div class="mt-3 d-flex ga-2 flex-wrap">
                <v-btn variant="outlined" prepend-icon="mdi-play-outline" :loading="previewLoading" @click="previewFromForm"> {{ $t('执行并预览（最多 50 行）') }} </v-btn>
              </div>
            </v-window-item>
          </v-window>
          <v-alert v-if="modalInfo && !isDb" type="success" variant="tonal" density="compact" class="mt-4">{{ modalInfo }}</v-alert>
          <v-alert v-if="modalError" type="error" variant="tonal" class="mt-4">{{ modalError }}</v-alert>
        </v-card-text>
        <v-card-actions>
          <v-spacer />
          <v-btn variant="text" @click="closeModal">{{ $t('取消') }}</v-btn>
          <v-btn color="primary" :loading="saving" prepend-icon="mdi-content-save-outline" @click="save">{{ $t('保存') }}</v-btn>
        </v-card-actions>
      </v-card>
    </v-dialog>

    <!-- Preview modal -->
    <v-dialog v-model="previewOpen" max-width="1620">
      <v-card>
        <v-card-title>
          <div class="dialog-title-row">
            <div> {{ $t('数据预览') }} <div class="dialog-subtitle">{{ previewTitle }}</div>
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
          <v-alert v-else-if="previewError" type="error" variant="tonal">{{ previewError }}</v-alert>
          <div v-else>
            <div class="d-flex align-center justify-space-between flex-wrap ga-2 mb-3">
              <span class="rs-count">
                <template v-if="previewData?.truncated && previewData?.totalRows == null">
                  {{ $t('数据量较大，仅显示前') }} <b>{{ previewData?.rows?.length ?? 0 }}</b> {{ $t('行') }}
                </template>
                <template v-else>
                  {{ $t('共') }} <b>{{ previewData?.totalRows ?? 0 }}</b> {{ $t('行，当前显示前') }} <b>{{ previewData?.rows?.length ?? 0 }}</b> {{ $t('行') }}
                </template>
              </span>
              <div class="d-flex align-center ga-2">
                <v-chip v-if="previewData?.fromCache" size="x-small" variant="tonal" color="success" :title="previewData?.cacheAt ? formatDateTime(previewData.cacheAt) : ''">{{ $t('来自抽取缓存') }}</v-chip>
                <v-chip size="x-small" variant="tonal" color="primary">{{ previewData?.columns?.length ?? 0 }} {{ $t('列') }}</v-chip>
              </div>
            </div>
            <v-alert v-for="(warning, wi) in previewData?.warnings || []" :key="wi" type="warning" variant="tonal" density="compact" class="mb-2">{{ warning }}</v-alert>
            <div class="preview-scroll">
              <v-table density="compact" class="preview-table">
                <thead>
                  <tr>
                    <th v-for="c in previewData?.columns || []" :key="c.name">
                      {{ c.name }}
                      <span class="text-caption rs-muted">({{ c.type }})</span>
                    </th>
                  </tr>
                </thead>
                <tbody>
                  <tr v-for="(row, idx) in previewData?.rows || []" :key="idx">
                    <td v-for="(cell, ci) in row" :key="ci">{{ cell }}</td>
                  </tr>
                </tbody>
              </v-table>
            </div>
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

    <v-dialog v-model="connectionDialog" max-width="980" persistent scrollable>
      <v-card>
        <v-card-title>
          <div class="dialog-title-row">
            <div>
              {{ $t('管理数据库连接') }}
              <div class="dialog-subtitle">{{ $t('一次配置连接字符串或 SQLite 文件，多个数据源可复用；修改连接会同步到引用它的数据源。') }}</div>
            </div>
            <v-btn variant="text" icon="mdi-close" size="small" @click="connectionDialog = false" />
          </div>
        </v-card-title>
        <v-card-text>
          <v-alert v-if="connectionError" type="error" variant="tonal" density="compact" class="mb-3">{{ connectionError }}</v-alert>
          <v-alert v-if="connectionNotice" type="success" variant="tonal" density="compact" class="mb-3">{{ connectionNotice }}</v-alert>

          <div class="d-flex align-center justify-space-between mb-2">
            <div class="rs-form-section-title">{{ $t('已保存的连接') }}</div>
            <v-btn size="small" variant="outlined" prepend-icon="mdi-plus" @click="newConnection">{{ $t('新增连接') }}</v-btn>
          </div>
          <v-alert v-if="!connections.length" type="info" variant="tonal" density="compact" class="mb-3">
            {{ $t('还没有保存的连接配置。') }}
          </v-alert>
          <v-table v-else density="compact" class="mb-4">
            <thead>
              <tr>
                <th>{{ $t('名称') }}</th>
                <th style="width: 100px">{{ $t('类型') }}</th>
                <th style="width: 100px">{{ $t('项目') }}</th>
                <th>{{ $t('连接位置') }}</th>
                <th style="width: 150px">{{ $t('操作') }}</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="conn in connections" :key="conn.id">
                <td>
                  <div>{{ conn.name }}</div>
                  <div class="text-caption rs-muted"><span class="rs-code">{{ conn.id }}</span></div>
                </td>
                <td>{{ connectionTypeLabel(conn.type) }}</td>
                <td>{{ conn.project || '默认项目' }}</td>
                <td class="text-medium-emphasis">{{ connectionLocation(conn) }}</td>
                <td>
                  <div class="rs-row-actions">
                    <v-btn v-if="auth.canManageDatasources" size="small" variant="text" prepend-icon="mdi-pencil-outline" @click="editConnection(conn)">{{ $t('编辑') }}</v-btn>
                    <v-btn v-if="auth.canManageDatasources" size="small" variant="text" color="error" icon="mdi-delete-outline" :title="$t('删除')" @click="removeConnection(conn)" />
                  </div>
                </td>
              </tr>
            </tbody>
          </v-table>

          <v-divider class="mb-4" />
          <div class="rs-form-section-title mb-2">
            {{ connectionEditingVersion > 0 ? $t('编辑连接') : $t('新增连接') }}
          </div>
          <div class="rs-form-grid">
            <v-text-field v-model="connectionForm.name" :label="$t('连接名称')" density="compact" variant="outlined" hide-details />
            <v-text-field v-model="connectionForm.id" :label="$t('连接 ID（新建可留空）')" :disabled="connectionEditingVersion > 0" density="compact" variant="outlined" hide-details placeholder="conn_xxx" />
            <v-select v-model="connectionForm.project" :items="projectChoices" :label="$t('所属项目')" density="compact" variant="outlined" hide-details />
            <v-select v-model="connectionForm.type" :items="databaseTypeOptions" item-title="title" item-value="value" :label="$t('数据库类型')" density="compact" variant="outlined" hide-details />
            <template v-if="connectionForm.type === 'sqlite'">
              <div class="span-2">
                <div class="d-flex ga-2 align-center flex-wrap">
                  <v-text-field v-model="connectionForm.filePath" :label="$t('SQLite 数据库文件（相对 data 目录或绝对路径）')" density="compact" variant="outlined" hide-details class="flex-grow-1" placeholder="data/uploads/example.db" />
                  <input ref="connectionFileInputRef" type="file" accept=".db,.sqlite,.sqlite3" style="display: none" @change="onConnectionFileSelected" />
                  <v-btn variant="outlined" :loading="connectionUploading" prepend-icon="mdi-upload" @click="connectionFileInputRef?.click()">
                    {{ connectionUploading ? $t('上传中…') : $t('上传 .db') }}
                  </v-btn>
                </div>
              </div>
            </template>
            <v-textarea
              v-model="connectionForm.connectionString"
              :label="connectionForm.type === 'sqlite' ? $t('连接字符串（可选，高级；留空使用上方文件）') : $t('连接字符串')"
              class="span-2"
              rows="2"
              density="compact"
              variant="outlined"
              hide-details
              :placeholder="connectionForm.type === 'postgres'
                ? 'Host=127.0.0.1;Port=5432;Database=mydb;Username=report;Password=***'
                : connectionForm.type === 'mysql'
                  ? 'Server=127.0.0.1;Port=3306;Database=mydb;User ID=root;Password=***;SslMode=None;AllowPublicKeyRetrieval=True'
                  : ''"
            />
            <v-text-field v-model="connectionForm.description" :label="$t('说明（可选）')" class="span-2" density="compact" variant="outlined" hide-details />
          </div>
          <div class="d-flex ga-2 mt-3 flex-wrap">
            <v-btn v-if="auth.canManageDatasources" variant="outlined" prepend-icon="mdi-connection" :loading="connectionTesting" @click="testConnectionProfile">{{ $t('测试连接') }}</v-btn>
            <v-spacer />
            <v-btn variant="text" @click="connectionDialog = false">{{ $t('关闭') }}</v-btn>
            <v-btn v-if="auth.canManageDatasources" color="primary" prepend-icon="mdi-content-save-outline" :loading="connectionSaving" @click="saveConnection">{{ $t('保存连接') }}</v-btn>
          </div>
        </v-card-text>
      </v-card>
    </v-dialog>

    <FolderMoveDialog
      v-model="folderDialog"
      kind="datasource"
      :item="folderTarget"
      :folders="folderOptions"
      @moved="load"
    />
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { apiFetch } from '../lib/api'
import { projectFilterTitle, useProjectFilter } from '../lib/projectFilter'
import { foldersFor, inFolder, loadFolders, useFolderFilter } from '../lib/folders'
import FolderMoveDialog from '../components/FolderMoveDialog.vue'
import ParamPicker from '../components/ParamPicker.vue'
import { fileNameOnly, formatDateTime } from '../lib/format'
import { locale, t } from '../i18n'
import { ALL_VALUE, dateParamHasTime, dateParamInputValue, normalizeAllSelection, normalizeDateParamInput, parameterOptionTitle, withAllOption } from '../lib/parameters'
import { collectDatasourceParameterRefs } from '../lib/datasourceParams'
import { EXCEL_FOLDER_MAX_FILES, matchExcelFolderFiles } from '../lib/excelFolder'
import { dependentParameterNames, expandReferencedParameterNames, sortParametersForCascade } from '../lib/parameterDeps'
import { applyParameterOrder, loadParameterOrder, moveParameter, saveParameterOrder } from '../lib/paramOrder'
import { useAuthStore } from '../stores/auth'
import { useFeatureStore } from '../stores/features'

type DatabaseConnection = {
  id: string
  name: string
  project?: string
  type: string
  filePath?: string
  connectionString?: string | null
  description?: string | null
  version?: number
  updatedAt?: string
}

type DataSource = {
  id: string
  name: string
  project?: string
  type?: string
  sourceIds?: string[]
  filePath: string
  extraFiles?: string[]
  filePattern?: string | null
  sourceFileNameColumn?: string | null
  connectionId?: string | null
  connectionString?: string | null
  table?: string | null
  dbSql?: string | null
  maxRows?: number | null
  groupBy?: string[]
  aggregates?: { function: string; field: string; alias: string }[]
  sheet?: string
  headerRow?: number
  dataStartRow?: number | null
  stopAtTotalRow?: boolean
  description?: string
  selectedColumns?: string[]
  filters?: any[]
  rowFilterSql?: string | null
  incrementalColumn?: string | null
  rowSecurity?: { name: string; roles: string[]; clause: string }[]
  customSql?: string | null
  computedColumns?: { name?: string; expression?: string; format?: string | null }[]
  inlineColumns?: { name?: string; type?: string }[]
  inlineRows?: (string | null)[][]
  updatedAt?: string
  version?: number
}

const auth = useAuthStore()
const features = useFeatureStore()

/// Fallback list: used until /api/datasources/providers answers, so the editor always works.
const fallbackTypeOptions = computed(() => [
  { title: t('Excel 文件'), value: 'excel' },
  { title: t('MySQL / MariaDB'), value: 'mysql' },
  { title: t('PostgreSQL'), value: 'postgres' },
  { title: t('SQLite'), value: 'sqlite' },
  { title: t('其他数据源（SQL 派生）'), value: 'derived' },
  { title: t('手填表格（无需上传）'), value: 'inline' },
])

/// Provider list served by the backend; a new database type needs no frontend change.
const providers = ref<{ id: string; displayName: string; kind: string; dialect?: string }[]>([])

const typeOptions = computed(() =>
  providers.value.length
    ? providers.value.map((provider) => ({ title: t(provider.displayName), value: provider.id }))
    : fallbackTypeOptions.value,
)

function providerOf(type: string) {
  return providers.value.find((provider) => provider.id === (type || '').toLowerCase())
}

const loading = ref(true)
const error = ref('')
const datasources = ref<DataSource[]>([])
const { projectFilter, projectOptions, projectChoices, setProjectNames, onProjectChange } = useProjectFilter()
const { folderFilter } = useFolderFilter()

const folderDialog = ref(false)
const folderTarget = ref<any>(null)
const folderOptions = computed(() => foldersFor('datasource', projectFilter.value))

function askFolder(item: any) {
  folderTarget.value = item
  folderDialog.value = true
}
const keyword = ref('')

const batchDialogOpen = ref(false)
const batchProject = ref('默认项目')
const batchUploading = ref(false)
const batchError = ref('')
const batchNotice = ref('')
const batchNoticeType = ref<'success' | 'error' | 'warning'>('success')
const batchFolderInputRef = ref<HTMLInputElement | null>(null)
const batchRules = ref<Record<string, string>>({})
const modalOpen = ref(false)
const editing = ref(false)
const editingVersion = ref(0)
const saving = ref(false)
const modalError = ref('')
const modalInfo = ref('')
const form = ref<any>({
  id: '',
  name: '',
  project: '默认项目',
  type: 'excel',
  filePath: '',
  extraFiles: [] as string[],
  sourceFileNameColumn: '',
  connectionId: '',
  connectionString: '',
  table: '',
  dbSql: '',
  maxRows: null as number | null,
  groupBy: [] as string[],
  aggregates: [] as { function: string; field: string; alias: string }[],
  sheet: '',
  headerRow: 1,
  description: '',
  selectedColumns: [] as string[],
  filters: [] as any[],
  rowFilterSql: '',
  incrementalColumn: '',
  customSql: '',
})
const sourceColumns = ref<string[]>([])
const typeOverrideOptions = computed(() => [
  { title: t('自动'), value: '' },
  { title: t('文本'), value: 'text' },
  { title: t('数字'), value: 'number' },
  { title: t('日期'), value: 'date' },
  { title: t('时间'), value: 'time' },
  { title: t('时间戳'), value: 'timestamp' },
  { title: t('布尔'), value: 'bool' },
])

const computedColumnNames = computed(() =>
  (form.value.computedColumns || [])
    .map((column: any) => String(column?.name || '').trim())
    .filter((name: string) => name.length > 0),
)

/// Source columns available for typing — computed columns get their type from the expression.
/// Source columns from the last read (persisted on the definition); computed columns are separate.
const columnRows = computed(() => {
  const names = new Set<string>()
  for (const column of form.value.columns || []) if (column?.name) names.add(column.name)
  for (const column of previewData.value?.columns || []) if (column?.name) names.add(column.name)
  for (const name of sourceColumns.value || []) if (name) names.add(name)
  for (const name of Object.keys(form.value.typeOverrides || {})) if (name) names.add(name)
  return [...names]
    .filter((name) => !computedColumnNames.value.includes(name))
    .map((name) => ({ name }))
})

/// Everything that can be shown/hidden: source columns plus computed columns.
const availableColumns = computed(() => {
  const names = new Set<string>()
  for (const name of sourceColumns.value || []) if (name) names.add(name)
  for (const column of previewData.value?.columns || []) if (column?.name) names.add(column.name)
  for (const name of computedColumnNames.value) names.add(name)
  for (const name of Object.keys(form.value.typeOverrides || {})) if (name) names.add(name)
  return [...names]
})

function isColumnVisible(name: string) {
  const selected = form.value.selectedColumns || []
  return selected.length === 0 || selected.includes(name)
}

function toggleColumn(name: string) {
  const all = availableColumns.value
  const selected = (form.value.selectedColumns || []).length
    ? [...form.value.selectedColumns]
    : [...all]
  const next = selected.includes(name)
    ? selected.filter((item) => item !== name)
    : [...selected, name]
  form.value.selectedColumns = all.filter((item) => next.includes(item))
}

function showAllColumns() {
  form.value.selectedColumns = []
}

function setTypeOverride(name: string, value: string) {
  const overrides: Record<string, string> = { ...(form.value.typeOverrides || {}) }
  if (!value) delete overrides[name]
  else overrides[name] = value
  form.value.typeOverrides = overrides
}

const loadingColumns = ref(false)
const editTab = ref('basic')

const sheets = ref<string[]>([])
const dbTables = ref<string[]>([])
const uploading = ref(false)
const uploadingExtra = ref(false)
const uploadingFolder = ref(false)
const extraFilesRef = ref<HTMLInputElement | null>(null)
const folderInputRef = ref<HTMLInputElement | null>(null)
const extraPathInput = ref('')
const inspecting = ref(false)
const testingConnection = ref(false)
const fileInputRef = ref<HTMLInputElement | null>(null)
const connections = ref<DatabaseConnection[]>([])
const connectionDialog = ref(false)
const connectionEditingVersion = ref(0)
const connectionForm = ref<any>(emptyConnectionForm())
const connectionError = ref('')
const connectionNotice = ref('')
const connectionSaving = ref(false)
const connectionTesting = ref(false)
const connectionUploading = ref(false)
const connectionFileInputRef = ref<HTMLInputElement | null>(null)

const isDerived = computed(() => form.value.type === 'derived')
const isInline = computed(() => form.value.type === 'inline')
const isDb = computed(() => {
  const provider = providerOf(form.value.type)
  if (provider) return provider.kind === 'database'
  return !isDerived.value && !isInline.value && form.value.type !== 'excel'
})

/// Hand-written tables: Text / Number / Date / Bool per column.
const aggregateFunctions = computed(() => [
  { title: t('求和 sum'), value: 'sum' },
  { title: t('计数 count'), value: 'count' },
  { title: t('平均 avg'), value: 'avg' },
  { title: t('最小 min'), value: 'min' },
  { title: t('最大 max'), value: 'max' },
])

const groupByOptions = computed(() => (form.value.columns || []).map((column: any) => column.name))
const aggregateFieldOptions = computed(() => ['', ...(form.value.columns || []).map((column: any) => column.name)])

/// Tenant roles available to row-level security rules: built-ins plus roles created by the tenant
/// administrator in 「租户成员 → 角色」. Loaded from /api/tenant/roles; built-ins are the fallback.
const roleList = ref<{ name: string; builtIn?: boolean }[]>([
  { name: 'Owner', builtIn: true },
  { name: 'Member', builtIn: true },
])
const roleOptions = computed(() =>
  roleList.value.map((role) => ({
    title:
      role.name.toLowerCase() === 'owner'
        ? t('所有者（Owner）')
        : role.name.toLowerCase() === 'member'
          ? t('成员（Member）')
          : role.name,
    value: role.name,
  })),
)

const totalRowActionOptions = computed(() => [
  { title: t('停止读取（默认）'), value: 'stop' },
  { title: t('跳过该行，继续读取后面的数据'), value: 'skip' },
])

const inlineTypeOptions = computed(() => [
  { title: t('文本'), value: 'Text' },
  { title: t('数字'), value: 'Number' },
  { title: t('日期'), value: 'Date' },
  { title: t('时间'), value: 'Time' },
  { title: t('时间戳'), value: 'Timestamp' },
  { title: t('布尔'), value: 'Bool' },
])
const isSqlite = computed(() => form.value.type === 'sqlite')
const isMySql = computed(() => form.value.type === 'mysql')
const isPostgres = computed(() => form.value.type === 'postgres')
const databaseTypeOptions = computed(() => {
  const items = providers.value
    .filter((provider) => provider.kind === 'database')
    .map((provider) => ({ title: t(provider.displayName), value: provider.id }))
  return items.length
    ? items
    : [
        { title: t('MySQL / MariaDB'), value: 'mysql' },
        { title: t('PostgreSQL'), value: 'postgres' },
        { title: t('SQLite'), value: 'sqlite' },
      ]
})
const connectionSelectOptions = computed(() => [
  { title: t('自定义连接（直接填写）'), value: '' },
  ...connections.value.map((connection) => ({
    title: `${connection.name}（${connectionTypeLabel(connection.type)}${connection.project ? ' · ' + connection.project : ''}）`,
    value: connection.id,
  })),
])
const selectedConnection = computed(() =>
  connections.value.find((connection) => connection.id === form.value.connectionId) || null,
)
const hasConnection = computed(() => !!selectedConnection.value)

function emptyConnectionForm(project?: string) {
  return {
    id: '',
    name: '',
    project: project || '默认项目',
    type: 'mysql',
    filePath: '',
    connectionString: '',
    description: '',
  }
}

function connectionTypeLabel(type: string) {
  const provider = providers.value.find((item) => item.id === (type || '').toLowerCase())
  if (provider) return t(provider.displayName)
  if (type === 'mysql') return 'MySQL / MariaDB'
  if (type === 'postgres') return 'PostgreSQL'
  if (type === 'sqlite') return 'SQLite'
  return type || t('数据库')
}

function connectionLocation(connection: DatabaseConnection) {
  if (connection.type === 'sqlite' && !connection.connectionString)
    return fileNameOnly(connection.filePath) || t('SQLite 数据库')
  return t('连接字符串已配置')
}

/// Inputs offered for a derived source: every other datasource (cycles are rejected server-side).
const derivedSourceOptions = computed(() =>
  (datasources.value || [])
    .filter((d) => d.id !== (form.value.id || '').trim())
    .map((d) => ({ title: `${d.name} (${d.id})`, value: d.id })),
)

const inlineImportText = ref('')

function addInlineColumn() {
  form.value.inlineColumns.push({ name: '', type: 'Text' })
  for (const row of form.value.inlineRows) row.push('')
}

function removeInlineColumn(index: number) {
  form.value.inlineColumns.splice(index, 1)
  for (const row of form.value.inlineRows) row.splice(index, 1)
}

function addInlineRow() {
  form.value.inlineRows.push(form.value.inlineColumns.map(() => ''))
}


function guessInlineType(value: string): string {
  const text = (value || '').trim()
  if (!text) return 'Text'
  if (/^-?\d+([.,]\d+)?$/.test(text)) return 'Number'
  if (/^\d{4}[-/]\d{1,2}[-/]\d{1,2}([ T].*)?$/.test(text)) return 'Date'
  return 'Text'
}

/// Parses pasted TSV/CSV: first line is the header, the rest are rows.
function importInlineText() {
  const text = (inlineImportText.value || '').replace(/\r\n/g, '\n').trim()
  if (!text) {
    modalError.value = t('请先粘贴表格文本')
    return
  }
  const lines = text.split('\n').filter((line) => line.trim().length > 0)
  const split = (line: string) => (line.includes('\t') ? line.split('\t') : line.split(','))
  const header = split(lines[0]).map((cell) => cell.trim())
  if (!header.length) {
    modalError.value = t('没有解析到表头')
    return
  }
  const body = lines.slice(1).map((line) => split(line).map((cell) => cell.trim()))
  form.value.inlineColumns = header.map((name, index) => ({
    name: name || `列${index + 1}`,
    type: guessInlineType(body[0]?.[index] ?? ''),
  }))
  form.value.inlineRows = body.map((cells) => header.map((_, index) => cells[index] ?? ''))
  inlineImportText.value = ''
  modalError.value = t('')
}

const allParameters = ref<any[]>([])
const previewOpen = ref(false)
const previewLoading = ref(false)
const previewError = ref('')
const previewTitle = ref('')
const previewData = ref<any>(null)
/// Definition behind the current preview (saved source or unsaved draft), used for export.
const previewDefinition = ref<any>(null)
const exporting = ref(false)
const previewParamDefs = ref<any[]>([])
const previewParams = ref<Record<string, string>>({})
/// Parameter values that produced the preview currently on screen; export reuses exactly these
/// so the downloaded file matches the displayed rows (even if a field was edited but not applied).
const previewAppliedParams = ref<Record<string, string>>({})
const previewOrderProject = ref('默认项目')
const dragParamIndex = ref<number | null>(null)
const dragOverParamIndex = ref<number | null>(null)
const PREVIEW_PARAM_ORDER_PREFIX = 'rs:preview-param-order:datasources:'
const resolvedParameterDefaults = ref<Record<string, string>>({})
const previewTarget = ref<any>(null)
let previewAbort: AbortController | null = null
const optionCache = new Map<string, string[]>()

function cancelPreviewRequest() {
  if (previewAbort) {
    previewAbort.abort()
    previewAbort = null
  }
}

watch(previewOpen, (open) => {
  if (!open) cancelPreviewRequest()
})

const optionRequestSeq = new Map<string, number>()

/// Resolve data-backed enum options with the current parameter values so dependent options
/// narrow as their parents change.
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

/// Only parameters referenced by the previewed datasource or its parent chain are offered.
/// Each one is prefilled with its default.
function preparePreviewParams(project: string) {
  const target = previewTarget.value
  previewOrderProject.value = project || '默认项目'
  const root = target?.kind === 'draft'
    ? target.definition
    : (previewDefinition.value || (datasources.value || []).find((item: any) => item?.id === target?.id))
  const usedNames = collectDatasourceParameterRefs(root, (id: string) => {
    const key = String(id || '').trim().toLowerCase()
    return (datasources.value || []).find((item: any) => String(item?.id || '').trim().toLowerCase() === key)
  })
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

/// After a parent value changes, reset enum descendants to 全部 and reload their narrowed options.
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

/// Every enum dropdown offers 全部 by default, plus the configured / datasource options.
function enumOptions(parameter: any) {
  return withAllOption(parameter.options || []).map((option: string) => ({ title: parameterOptionTitle(option), value: option }))
}

async function reloadPreview() {
  const target = previewTarget.value
  if (!target) return
  cancelPreviewRequest()
  const controller = new AbortController()
  previewAbort = controller
  previewLoading.value = true
  previewError.value = t('')
  const applied = { ...previewParams.value }
  try {
    if (target.kind === 'saved') {
      previewData.value = await apiFetch(`/api/datasources/${encodeURIComponent(target.id)}/preview?limit=30`, {
        method: 'POST',
        body: JSON.stringify({ params: applied }),
        signal: controller.signal,
      })
    } else {
      previewData.value = await apiFetch('/api/datasources/preview', {
        method: 'POST',
        body: JSON.stringify({ definition: target.definition, limit: 50, params: applied }),
        signal: controller.signal,
      })
    }
    previewAppliedParams.value = applied
  } catch (e: any) {
    if (e?.name === 'AbortError') return
    previewError.value = e?.message || (typeof e === 'string' ? e : t('预览失败'))
  } finally {
    if (previewAbort === controller) {
      previewAbort = null
      previewLoading.value = false
    }
  }
}


const filteredDatasources = computed(() => {
  let items = datasources.value
  if (projectFilter.value !== '全部项目') {
    items = items.filter((d) => (d.project || '默认项目') === projectFilter.value)
  }
  if (folderFilter.value && folderFilter.value !== '全部分组') {
    items = items.filter((d) => inFolder(d, folderFilter.value))
  }
  const query = keyword.value.trim().toLowerCase()
  if (query) {
    items = items.filter((d) =>
      [d.name, d.id, d.filePath, ...(d.extraFiles || []), d.sheet, d.type, d.table, d.dbSql, d.connectionString, d.description].some((value) =>
        String(value || '').toLowerCase().includes(query),
      ),
    )
  }
  return items
})

function sourceTypeOf(ds: DataSource): string {
  const type = (ds.type || 'excel').toLowerCase()
  return type === 'mysql' || type === 'postgres' || type === 'sqlite' || type === 'derived' || type === 'inline' ? type : 'excel'
}

function sourceTypeLabel(ds: DataSource): string {
  const type = sourceTypeOf(ds)
  const provider = providerOf(type)
  if (provider) return t(provider.displayName)
  if (type === 'mysql') return 'MySQL'
  if (type === 'postgres') return 'PostgreSQL'
  if (type === 'sqlite') return 'SQLite'
  if (type === 'derived') return t('SQL 派生')
  return type === 'inline' ? t('手填表') : 'Excel'
}

function sourceTypeColor(ds: DataSource): string {
  const type = sourceTypeOf(ds)
  if (type === 'mysql') return 'orange'
  if (type === 'postgres') return 'indigo'
  if (type === 'sqlite') return 'blue'
  if (type === 'derived') return 'deep-purple'
  return type === 'inline' ? 'cyan' : 'teal'
}

function sourceTypeIcon(ds: DataSource): string {
  const type = sourceTypeOf(ds)
  if (type === 'excel') return 'mdi-microsoft-excel'
  if (type === 'sqlite') return 'mdi-database-outline'
  if (type === 'derived') return 'mdi-source-branch'
  return type === 'inline' ? 'mdi-table-edit' : 'mdi-database'
}

function sourceTypeIconClass(ds: DataSource): string {
  const type = sourceTypeOf(ds)
  if (type === 'mysql') return 'orange'
  if (type === 'postgres') return 'indigo'
  if (type === 'sqlite') return 'blue'
  return type === 'derived' ? 'purple' : type === 'inline' ? 'blue' : ''
}

function sourceLocation(ds: DataSource): string {
  const type = sourceTypeOf(ds)
  if (type === 'mysql' || type === 'postgres') return ds.dbSql ? t('自定义查询 SQL') : ds.table || t('未选择表')
  if (type === 'sqlite') return fileNameOnly(ds.filePath) || t('SQLite 数据库')
  if (type === 'derived') {
    const count = (ds.sourceIds || []).length
    return count > 0 ? t('依赖 {count} 个数据源', { count }) : t('未选择依赖数据源')
  }
  if (type === 'inline') {
    if (ds.customSql) return t('SQL 生成')
    return t('{rows} 行 × {cols} 列', { rows: (ds.inlineRows || []).length, cols: (ds.inlineColumns || []).length })
  }
  const base = fileNameOnly(ds.filePath) || ds.filePath || t('未设置文件')
  const extra = (ds.extraFiles || []).length
  return extra > 0 ? t('{name} 等 {count} 个文件', { name: base, count: extra + 1 }) : base
}

function sourceDetail(ds: DataSource): string {
  const type = sourceTypeOf(ds)
  const shared = ds.connectionId
    ? t('连接：{name}', { name: connections.value.find((item) => item.id === ds.connectionId)?.name || ds.connectionId })
    : ''
  if (type === 'mysql') return [shared, ds.description || (ds.table ? t('表：{name}', { name: ds.table }) : t('MySQL 数据库'))].filter(Boolean).join(' · ')
  if (type === 'postgres') return [shared, ds.description || (ds.table ? t('表：{name}', { name: ds.table }) : t('PostgreSQL 数据库'))].filter(Boolean).join(' · ')
  if (type === 'sqlite') {
    const target = ds.table ? t('表：{name}', { name: ds.table }) : ds.dbSql ? t('自定义查询 SQL') : ''
    return [shared, target, ds.description].filter(Boolean).join(' · ') || ds.filePath
  }
  if (type === 'derived') {
    return [ds.customSql ? t('SQL 派生') : t('未填写 SQL'), ds.description].filter(Boolean).join(' · ')
  }
  if (type === 'inline') {
    return [ds.customSql ? t('SQL 生成') : t('手填数据'), ds.description].filter(Boolean).join(' · ')
  }
  const sheet = ds.sheet ? t('工作表：{name}', { name: ds.sheet }) : ''
  return [sheet, ds.description].filter(Boolean).join(' · ') || ds.filePath
}

async function load() {
  loading.value = true
  error.value = t('')
  try {
    const s = await apiFetch<any>('/api/state')
    datasources.value = s.datasources || []
    connections.value = s.connections || []
    try {
      providers.value = await apiFetch<any[]>('/api/datasources/providers')
    } catch {
      providers.value = []
    }
    try {
      const roles = await apiFetch<{ name: string; builtIn?: boolean }[]>('/api/tenant/roles')
      if (Array.isArray(roles) && roles.length) roleList.value = roles
    } catch {
      // keep the built-in fallback (Owner / Member)
    }
    allParameters.value = s.parameters || []
    resolvedParameterDefaults.value = s.parameterDefaults || {}
    setProjectNames([
      ...(s.projects || []).map((project: any) => project?.name ?? project),
      ...(s.datasources || []).map((source: any) => source.project || '默认项目'),
      ...(s.connections || []).map((connection: any) => connection.project || '默认项目'),
    ])
  } catch (e: any) {
    error.value = e?.message || t('加载失败')
  } finally {
    loading.value = false
  }
  void loadFolders()
}

function openNew() {
  if (!auth.canManageDatasources) return
  editing.value = false
  editingVersion.value = 0
  modalError.value = t('')
  modalInfo.value = ''
  sheets.value = []
  dbTables.value = []
  sourceColumns.value = []
  editTab.value = 'basic'
  const defaultProject = projectFilter.value !== '全部项目' ? projectFilter.value : '默认项目'
  form.value = {
    id: '',
    name: '',
    project: defaultProject,
    type: 'excel',
    filePath: '',
    extraFiles: [],
    filePattern: '',
    sourceFileNameColumn: '',
    connectionId: '',
    connectionString: '',
    table: '',
    dbSql: '',
    maxRows: null,
    groupBy: [],
    aggregates: [],
    sheet: '',
    headerRow: 1,
    dataStartRow: null,
    stopAtTotalRow: true,
    totalRowKeywordsText: '',
    totalRowAction: 'stop',
    description: '',
    selectedColumns: [],
    columns: [],
    typeOverrides: {},
    filters: [],
    rowFilterSql: '',
    incrementalColumn: '',
    rowSecurity: [],
    customSql: '',
    sourceIds: [],
    computedColumns: [],
    inlineColumns: [{ name: '', type: 'Text' }],
    inlineRows: [],
    inlineUseSql: false,
  }
  inlineImportText.value = ''
  extraPathInput.value = ''
  modalOpen.value = true
}

function openEdit(ds: DataSource) {
  editing.value = true
  editingVersion.value = Number(ds.version) || 0
  modalError.value = t('')
  modalInfo.value = ''
  sheets.value = []
  dbTables.value = []
  sourceColumns.value = []
  editTab.value = 'basic'
  form.value = {
    id: ds.id,
    name: ds.name,
    project: ds.project || '默认项目',
    type: ds.type || 'excel',
    filePath: ds.filePath || '',
    extraFiles: Array.isArray(ds.extraFiles) ? [...ds.extraFiles] : [],
    filePattern: ds.filePattern || '',
    sourceFileNameColumn: ds.sourceFileNameColumn || '',
    connectionId: ds.connectionId || '',
    connectionString: ds.connectionString || '',
    table: ds.table || '',
    dbSql: ds.dbSql || '',
    maxRows: ds.maxRows || null,
    groupBy: Array.isArray((ds as any).groupBy) ? [...(ds as any).groupBy] : [],
    aggregates: Array.isArray((ds as any).aggregates)
      ? (ds as any).aggregates.map((item: any) => ({
          function: item.function || 'sum',
          field: item.field || '',
          alias: item.alias || '',
        }))
      : [],
    sheet: ds.sheet || '',
    dataStartRow: ds.dataStartRow ?? null,
    stopAtTotalRow: ds.stopAtTotalRow !== false,
    totalRowKeywordsText: ((ds as any).totalRowKeywords || []).join(','),
    totalRowAction: (ds as any).totalRowAction === 'skip' ? 'skip' : 'stop',
    headerRow: ds.headerRow || 1,
    description: ds.description || '',
    selectedColumns: Array.isArray(ds.selectedColumns) ? [...ds.selectedColumns] : [],
    typeOverrides: (ds as any).typeOverrides && typeof (ds as any).typeOverrides === 'object' ? { ...(ds as any).typeOverrides } : {},
    columns: Array.isArray((ds as any).columns) ? (ds as any).columns.map((c: any) => ({ name: c.name || '', type: c.type || 'Text' })) : [],
    filters: Array.isArray(ds.filters) ? JSON.parse(JSON.stringify(ds.filters)) : [],
    rowFilterSql: ds.rowFilterSql || '',
    incrementalColumn: ds.incrementalColumn || '',
    rowSecurity: Array.isArray((ds as any).rowSecurity)
      ? (ds as any).rowSecurity.map((rule: any) => ({
          name: rule.name || '',
          roles: Array.isArray(rule.roles) ? [...rule.roles] : [],
          clause: rule.clause || '',
        }))
      : [],
    customSql: ds.customSql || '',
    sourceIds: Array.isArray(ds.sourceIds) ? [...ds.sourceIds] : [],
    computedColumns: Array.isArray(ds.computedColumns)
      ? ds.computedColumns.map((c: any) => ({ name: c.name || '', expression: c.expression || '', format: c.format || '' }))
      : [],
    inlineColumns: Array.isArray(ds.inlineColumns)
      ? ds.inlineColumns.map((c: any) => ({ name: c.name || '', type: c.type || 'Text' }))
      : [],
    inlineRows: Array.isArray(ds.inlineRows)
      ? ds.inlineRows.map((row: any[]) => (row || []).map((cell) => (cell == null ? '' : String(cell))))
      : [],
    inlineUseSql: !!ds.customSql,
  }
  extraPathInput.value = ''
  modalOpen.value = true
}

function onTypeChange() {
  modalError.value = t('')
  modalInfo.value = ''
  form.value.connectionId = ''
  sheets.value = []
  dbTables.value = []
  sourceColumns.value = []
}

function onConnectionChange(connectionId: string) {
  const connection = connections.value.find((item) => item.id === connectionId)
  if (!connection) return
  form.value.type = connection.type
  form.value.filePath = ''
  form.value.connectionString = ''
  dbTables.value = []
  sourceColumns.value = []
  modalInfo.value = ''
}

function baseDefinition(): any {
  return {
    id: form.value.id || 'tmp',
    name: form.value.name || 'tmp',
    project: form.value.project || '默认项目',
    type: form.value.type || 'excel',
    filePath: (form.value.filePath || '').trim(),
    extraFiles: (form.value.extraFiles || []).map((f: string) => f.trim()).filter(Boolean),
    filePattern: (form.value.filePattern || '').trim() || null,
    sourceFileNameColumn: (form.value.sourceFileNameColumn || '').trim() || null,
    connectionId: isDb.value ? (form.value.connectionId || null) : null,
    connectionString: (form.value.connectionString || '').trim() || null,
    table: (form.value.table || '').trim() || null,
    dbSql: (form.value.dbSql || '').trim() || null,
    maxRows: form.value.maxRows ? Number(form.value.maxRows) : null,
    groupBy: [...(form.value.groupBy || [])],
    aggregates: (form.value.aggregates || [])
      .filter((item: any) => item && item.function)
      .map((item: any) => ({ function: item.function, field: item.field || '', alias: item.alias || '' })),
    sheet: (form.value.sheet || '').trim(),
    headerRow: Number(form.value.headerRow) || 1,
    sourceIds: isDerived.value ? (form.value.sourceIds || []).filter(Boolean) : [],
    inlineColumns: isInline.value && !form.value.inlineUseSql
      ? (form.value.inlineColumns || [])
          .filter((c: any) => (c?.name || '').trim())
          .map((c: any) => ({ name: c.name.trim(), type: c.type || 'Text' }))
      : [],
    inlineRows: isInline.value && !form.value.inlineUseSql
      ? (form.value.inlineRows || []).map((row: any[]) => (row || []).map((cell: any) => (cell == null || cell === '' ? null : String(cell))))
      : [],
    computedColumns: (form.value.computedColumns || [])
      .filter((c: any) => (c?.name || '').trim() || (c?.expression || '').trim())
      .map((c: any) => ({
        name: (c.name || '').trim(),
        expression: (c.expression || '').trim(),
        format: (c.format || '').trim() || null,
      })),
  }
}

function fullDefinition(): any {
  return {
    ...baseDefinition(),
    selectedColumns: form.value.selectedColumns || [],
    filters: form.value.filters || [],
    rowFilterSql: (form.value.rowFilterSql || '').trim() || null,
    incrementalColumn: (form.value.incrementalColumn || '').trim() || null,
    rowSecurity: (form.value.rowSecurity || [])
      .filter((rule: any) => (rule.clause || '').trim())
      .map((rule: any) => ({
        name: (rule.name || '').trim(),
        roles: [...(rule.roles || [])],
        clause: rule.clause.trim(),
      })),
    customSql: isInline.value && !form.value.inlineUseSql
      ? null
      : (form.value.customSql || '').trim() || null,
  }
}

function closeModal() {
  modalOpen.value = false
}

function triggerUpload() {
  fileInputRef.value?.click()
}

function triggerFolderUpload() {
  if (!uploadingFolder.value) folderInputRef.value?.click()
}

const batchExcelSources = computed(() =>
  datasources.value.filter((ds) =>
    sourceTypeOf(ds) === 'excel' && (ds.project || '默认项目') === batchProject.value,
  ),
)

function batchRuleFallback(ds: DataSource): string {
  return `*${String(ds.name || '').trim()}*`
}

function batchRuleFor(ds: DataSource): string {
  const edited = batchRules.value[ds.id]
  const rule = edited !== undefined ? edited : (ds.filePattern || '')
  return String(rule || '').trim()
}

function resetBatchRules() {
  const map: Record<string, string> = {}
  for (const ds of batchExcelSources.value) map[ds.id] = String(ds.filePattern || '')
  batchRules.value = map
}

function onBatchProjectChange(value: unknown) {
  batchProject.value = String(value ?? '')
  batchError.value = ''
  resetBatchRules()
}

function openBatchDialog() {
  if (!auth.canManageDatasources) return
  batchError.value = ''
  batchProject.value =
    projectFilter.value !== '全部项目' && projectChoices.value.includes(projectFilter.value)
      ? projectFilter.value
      : (projectChoices.value.includes('默认项目') ? '默认项目' : (projectChoices.value[0] || '默认项目'))
  resetBatchRules()
  batchDialogOpen.value = true
}

function triggerBatchFolder() {
  if (!batchUploading.value) batchFolderInputRef.value?.click()
}

async function onBatchFolderSelected(e: Event) {
  const input = e.target as HTMLInputElement
  const files = Array.from(input.files || [])
  if (!files.length) {
    if (input) input.value = ''
    return
  }
  batchError.value = ''
  batchNotice.value = ''
  const sources = batchExcelSources.value
  if (!sources.length) {
    batchError.value = t('该项目没有可匹配的 Excel 数据源')
    if (input) input.value = ''
    return
  }
  const plans: { ds: DataSource; matched: File[]; rule: string }[] = []
  const skipped: string[] = []
  const unmatched: string[] = []
  for (const ds of sources) {
    const rule = batchRuleFor(ds)
    const result = matchExcelFolderFiles(files, rule, ds.name)
    if (result.error === 'needs-name' || result.error === 'needs-rule') {
      skipped.push(t('{name}：缺少可用的数据源名称或匹配规则，已跳过', { name: ds.name }))
      continue
    }
    if (!result.matched.length) {
      unmatched.push(ds.name)
      continue
    }
    if (result.matched.length > EXCEL_FOLDER_MAX_FILES) {
      skipped.push(t('{name}：匹配到 {count} 个文件，超过单数据源最多 {max} 个文件的上限，已跳过', {
        name: ds.name,
        count: result.matched.length,
        max: EXCEL_FOLDER_MAX_FILES,
      }))
      continue
    }
    plans.push({ ds, matched: result.matched, rule })
  }
  if (!plans.length) {
    batchError.value = skipped.length
      ? skipped.join('；')
      : t('所选文件夹中没有匹配当前项目数据源的 .xlsx / .xlsm 文件')
    if (input) input.value = ''
    return
  }
  const uniqueFiles = Array.from(new Set(plans.flatMap((plan) => plan.matched)))
  const replaceCount = plans.filter((plan) => !!(plan.ds.filePath || (plan.ds.extraFiles || []).length)).length
  if (replaceCount > 0 &&
      !confirm(t('将更新 {sources} 个数据源（共 {files} 个匹配文件、{unique} 个文件需上传），其中 {replace} 个数据源已有文件列表会被替换，继续？', {
        sources: plans.length,
        files: plans.reduce((sum, plan) => sum + plan.matched.length, 0),
        unique: uniqueFiles.length,
        replace: replaceCount,
      }))) {
    if (input) input.value = ''
    return
  }
  batchUploading.value = true
  try {
    const uploaded = new Map<File, string>()
    for (const file of uniqueFiles) uploaded.set(file, await uploadFileToServer(file))
    const updated: string[] = []
    const failures: string[] = [...skipped]
    for (const plan of plans) {
      const paths = plan.matched.map((file) => uploaded.get(file)).filter((path): path is string => !!path)
      if (!paths.length) continue
      try {
        await apiFetch('/api/datasources', {
          method: 'POST',
          body: JSON.stringify({
            ...plan.ds,
            filePattern: plan.rule || null,
            filePath: paths[0],
            extraFiles: paths.slice(1),
          }),
        })
        updated.push(t('{name}（{count} 个文件）', { name: plan.ds.name, count: paths.length }))
      } catch (err: any) {
        failures.push(t('{name}：{message}', { name: plan.ds.name, message: err?.message || t('保存失败') }))
      }
    }
    batchDialogOpen.value = false
    await load()
    const parts: string[] = []
    if (updated.length) parts.push(t('已更新 {count} 个数据源：{list}', { count: updated.length, list: updated.join('、') }))
    if (unmatched.length) parts.push(t('未匹配到文件（保持原样）：{list}', { list: unmatched.join('、') }))
    if (failures.length) parts.push(t('跳过 / 失败：{list}', { list: failures.join('；') }))
    batchNotice.value = parts.join('；')
    batchNoticeType.value = !updated.length
      ? 'error'
      : ((failures.length || unmatched.length) ? 'warning' : 'success')
  } catch (err: any) {
    batchError.value = err?.message || t('上传失败')
  } finally {
    batchUploading.value = false
    if (input) input.value = ''
  }
}

function triggerExtraUpload() {
  extraFilesRef.value?.click()
}

async function uploadFileToServer(file: File): Promise<string> {
  const fd = new FormData()
  fd.append('file', file)
  const res = await fetch('/api/uploads', { method: 'POST', body: fd, credentials: 'include', headers: { 'Accept-Language': locale.value } })
  const text = await res.text()
  let data: any = null
  try { data = text ? JSON.parse(text) : null } catch { data = text }
  if (!res.ok) throw new Error((data && (data.error || data.message)) || t('上传失败: {status}', { status: res.status }))
  return data.path as string
}

function addExtraFile(path: string) {
  const value = (path || '').trim()
  if (!value) return
  if (value.toLowerCase() === (form.value.filePath || '').trim().toLowerCase()) return
  const list: string[] = form.value.extraFiles || []
  if (list.some((f) => f.toLowerCase() === value.toLowerCase())) return
  form.value.extraFiles = [...list, value]
}

function addExtraPath() {
  if (!extraPathInput.value.trim()) return
  addExtraFile(extraPathInput.value)
  extraPathInput.value = ''
}

function removeExtraFile(index: number) {
  const list = [...(form.value.extraFiles || [])]
  list.splice(index, 1)
  form.value.extraFiles = list
}

async function onFolderSelected(e: Event) {
  const input = e.target as HTMLInputElement
  const files = Array.from(input.files || [])
  if (!files.length) {
    if (input) input.value = ''
    return
  }
  modalError.value = ''
  modalInfo.value = ''
  const result = matchExcelFolderFiles(files, form.value.filePattern, form.value.name)
  if (result.error === 'needs-name') {
    modalError.value = t('文件名规则里的 {name} 需要先填写数据源名称')
    if (input) input.value = ''
    return
  }
  if (result.error === 'needs-rule') {
    modalError.value = t('请先填写数据源名称或文件名匹配规则，再选择文件夹')
    if (input) input.value = ''
    return
  }
  if (!result.matched.length) {
    modalError.value = t('文件夹中没有符合规则的 .xlsx / .xlsm 文件')
    if (input) input.value = ''
    return
  }
  if (result.matched.length > EXCEL_FOLDER_MAX_FILES) {
    modalError.value = t('匹配到 {count} 个文件，超过单数据源最多 {max} 个 Excel 文件的限制，请缩小文件夹范围或调整规则', {
      count: result.matched.length,
      max: EXCEL_FOLDER_MAX_FILES,
    })
    if (input) input.value = ''
    return
  }
  if ((form.value.filePath || (form.value.extraFiles || []).length) &&
      !confirm(t('将用匹配到的 {count} 个文件替换当前文件列表，继续？', { count: result.matched.length }))) {
    if (input) input.value = ''
    return
  }
  uploadingFolder.value = true
  try {
    const uploaded: string[] = []
    for (const file of result.matched) uploaded.push(await uploadFileToServer(file))
    form.value.filePath = uploaded[0] || ''
    form.value.extraFiles = uploaded.slice(1)
    if (!form.value.name?.trim()) {
      const relative = String((result.matched[0] as any).webkitRelativePath || '')
      const folder = relative.includes('/') ? relative.split('/')[0] : ''
      form.value.name = folder || result.matched[0].name.replace(/\.[^.]+$/, '')
    }
    sheets.value = []
    dbTables.value = []
    sourceColumns.value = []
    await doInspect()
    if (!modalError.value) {
      modalInfo.value = t('已匹配并上传 {count} 个文件（1 个主文件 + {extra} 个合并文件）', {
        count: uploaded.length,
        extra: Math.max(0, uploaded.length - 1),
      })
    }
  } catch (err: any) {
    modalError.value = err?.message || t('上传失败')
  } finally {
    uploadingFolder.value = false
    if (input) input.value = ''
  }
}

async function onExtraFilesSelected(e: Event) {
  const input = e.target as HTMLInputElement
  const files = Array.from(input.files || [])
  if (!files.length) return
  uploadingExtra.value = true
  modalError.value = t('')
  try {
    for (const file of files) addExtraFile(await uploadFileToServer(file))
    modalInfo.value = t('已添加 {count} 个合并文件', { count: files.length })
  } catch (err: any) {
    modalError.value = err?.message || t('上传失败')
  } finally {
    uploadingExtra.value = false
    if (input) input.value = ''
  }
}

async function onFileSelected(e: Event) {
  const input = e.target as HTMLInputElement
  const file = input.files?.[0]
  if (!file) return
  uploading.value = true
  modalError.value = t('')
  try {
    const fd = new FormData()
    fd.append('file', file)
    const res = await fetch('/api/uploads', {
      method: 'POST',
      body: fd,
      credentials: 'include',
      headers: { 'Accept-Language': locale.value },
    })
    const text = await res.text()
    let data: any = null
    try {
      data = text ? JSON.parse(text) : null
    } catch {
      data = text
    }
    if (!res.ok) throw new Error((data && (data.error || data.message)) || t('上传失败: {status}', { status: res.status }))
    form.value.filePath = data.path
    const ext = (file.name.split('.').pop() || '').toLowerCase()
    const sqliteFile = ['db', 'sqlite', 'sqlite3'].includes(ext)
    form.value.type = sqliteFile ? 'sqlite' : 'excel'
    if (sqliteFile) {
      form.value.sheet = ''
      sheets.value = []
      dbTables.value = []
      sourceColumns.value = []
    }
    if (!form.value.name) {
      form.value.name = file.name.replace(/\.[^.]+$/, '')
    }
    sheets.value = []
    await doInspect()
  } catch (e: any) {
    modalError.value = e?.message || t('上传失败')
  } finally {
    uploading.value = false
    if (input) input.value = ''
  }
}

async function loadColumns() {
  if (!isDb.value && (!form.value.filePath?.trim() || !form.value.sheet?.trim())) {
    modalError.value = t('请先填写文件路径并选择工作表')
    return
  }
  if (isDb.value && !form.value.table?.trim() && !form.value.dbSql?.trim()) {
    modalError.value = t('请先选择数据库表或填写查询 SQL')
    return
  }
  loadingColumns.value = true
  modalError.value = t('')
  try {
    const def: any = {
      ...baseDefinition(),
      // 读取列只读原始列：不带计算列（计算列依赖已设好的类型，读列阶段还没有列类型可依赖）
      computedColumns: [],
      selectedColumns: [],
      typeOverrides: { ...(form.value.typeOverrides || {}) },
      filters: [],
      columns: (form.value.columns || []).map((c: any) => ({ name: c.name, type: c.type })),
      rowFilterSql: null,
      incrementalColumn: null,
      customSql: null,
    }
    const res = await apiFetch<any>('/api/datasources/schema', {
      method: 'POST',
      body: JSON.stringify({ definition: def, params: previewParams.value }),
    })
    const cols = Array.isArray(res?.columns) ? res.columns.map((c: any) => c.name) : []
    sourceColumns.value = cols
    form.value.columns = Array.isArray(res?.columns)
      ? res.columns.map((c: any) => ({ name: c.name || '', type: c.type || 'Text' }))
      : []
    const known = new Set([...cols, ...computedColumnNames.value])
    form.value.selectedColumns = (form.value.selectedColumns || []).filter((name: string) => known.has(name))
  } catch (e: any) {
    modalError.value = e?.message || t('加载列失败')
  } finally {
    loadingColumns.value = false
  }
}

async function previewFromForm() {
  if (!isDb.value && !isInline.value && !form.value.filePath?.trim()) {
    modalError.value = t('请先填写文件路径')
    return
  }
  if (!isDb.value && !isInline.value && !form.value.sheet?.trim()) {
    modalError.value = t('请先选择工作表')
    return
  }
  if (isDb.value && !form.value.table?.trim() && !form.value.dbSql?.trim()) {
    modalError.value = t('请先选择数据库表或填写查询 SQL')
    return
  }
  cancelPreviewRequest()
  const controller = new AbortController()
  previewAbort = controller
  previewLoading.value = true
  modalError.value = t('')
  try {
    const def: any = fullDefinition()
    previewTarget.value = { kind: 'draft', definition: def }
    preparePreviewParams(form.value.project || '默认项目')
    void resolvePreviewOptions()
    const applied = { ...previewParams.value }
    const res = await apiFetch<any>('/api/datasources/preview', {
      method: 'POST',
      body: JSON.stringify({ definition: def, limit: 50, params: applied }),
      signal: controller.signal,
    })
    previewTitle.value = form.value.name || form.value.id || t('草稿')
    previewData.value = res
    previewAppliedParams.value = applied
    previewDefinition.value = def
    previewOpen.value = true
  } catch (e: any) {
    if (e?.name === 'AbortError') return
    modalError.value = e?.message || (typeof e === 'string' ? e : t('预览失败'))
  } finally {
    if (previewAbort === controller) {
      previewAbort = null
      previewLoading.value = false
    }
  }
}

async function refreshConnections() {
  try {
    connections.value = await apiFetch<DatabaseConnection[]>('/api/connections')
  } catch {
    // Keep the current list; the next state load refreshes it.
  }
}

function openConnections() {
  connectionError.value = ''
  connectionNotice.value = ''
  connectionEditingVersion.value = 0
  connectionForm.value = emptyConnectionForm(form.value.project || '默认项目')
  connectionDialog.value = true
  void refreshConnections()
}

function newConnection() {
  connectionError.value = ''
  connectionNotice.value = ''
  connectionEditingVersion.value = 0
  connectionForm.value = emptyConnectionForm(form.value.project || '默认项目')
}

function editConnection(connection: DatabaseConnection) {
  connectionError.value = ''
  connectionNotice.value = ''
  connectionEditingVersion.value = Number(connection.version) || 0
  connectionForm.value = {
    id: connection.id,
    name: connection.name,
    project: connection.project || '默认项目',
    type: connection.type || 'mysql',
    filePath: connection.filePath || '',
    connectionString: connection.connectionString || '',
    description: connection.description || '',
  }
}

async function testConnectionProfile() {
  connectionError.value = ''
  connectionNotice.value = ''
  if (!connectionForm.value.name?.trim()) {
    connectionError.value = t('请填写连接名称')
    return
  }
  if (!connectionForm.value.type) {
    connectionError.value = t('请选择数据库类型')
    return
  }
  if (connectionForm.value.type === 'sqlite' && !connectionForm.value.filePath?.trim() && !connectionForm.value.connectionString?.trim()) {
    connectionError.value = t('请选择 SQLite 数据库文件或填写连接字符串')
    return
  }
  if (connectionForm.value.type !== 'sqlite' && !connectionForm.value.connectionString?.trim()) {
    connectionError.value = t('请填写连接字符串')
    return
  }
  connectionTesting.value = true
  try {
    await apiFetch('/api/datasources/db/test', {
      method: 'POST',
      body: JSON.stringify({
        definition: {
          id: 'tmp_connection',
          name: connectionForm.value.name.trim(),
          project: connectionForm.value.project || '默认项目',
          type: connectionForm.value.type,
          filePath: (connectionForm.value.filePath || '').trim(),
          connectionString: (connectionForm.value.connectionString || '').trim() || null,
        },
      }),
    })
    connectionNotice.value = t('连接测试成功。')
  } catch (e: any) {
    connectionError.value = e?.message || t('连接测试失败')
  } finally {
    connectionTesting.value = false
  }
}

async function saveConnection() {
  connectionError.value = ''
  connectionNotice.value = ''
  if (!connectionForm.value.name?.trim()) {
    connectionError.value = t('请填写连接名称')
    return
  }
  if (connectionForm.value.type === 'sqlite' && !connectionForm.value.filePath?.trim() && !connectionForm.value.connectionString?.trim()) {
    connectionError.value = t('请选择 SQLite 数据库文件或填写连接字符串')
    return
  }
  if (connectionForm.value.type !== 'sqlite' && !connectionForm.value.connectionString?.trim()) {
    connectionError.value = t('请填写连接字符串')
    return
  }
  connectionSaving.value = true
  try {
    const saved = await apiFetch<DatabaseConnection>('/api/connections', {
      method: 'POST',
      body: JSON.stringify({
        id: connectionForm.value.id?.trim() || 'conn_' + Math.random().toString(36).slice(2, 10),
        name: connectionForm.value.name.trim(),
        project: (connectionForm.value.project || '默认项目').trim(),
        type: connectionForm.value.type,
        filePath: (connectionForm.value.filePath || '').trim(),
        connectionString: (connectionForm.value.connectionString || '').trim() || null,
        description: (connectionForm.value.description || '').trim() || null,
        version: connectionEditingVersion.value,
      }),
    })
    await refreshConnections()
    form.value.connectionId = saved.id
    form.value.type = saved.type
    form.value.filePath = ''
    form.value.connectionString = ''
    connectionDialog.value = false
    modalInfo.value = t('连接配置已保存')
  } catch (e: any) {
    connectionError.value = e?.message || t('保存连接失败')
  } finally {
    connectionSaving.value = false
  }
}

async function removeConnection(connection: DatabaseConnection) {
  if (!confirm(t('删除连接配置「{name}」？', { name: connection.name }))) return
  connectionError.value = ''
  connectionNotice.value = ''
  try {
    await apiFetch(`/api/connections/${encodeURIComponent(connection.id)}`, { method: 'DELETE' })
    if (form.value.connectionId === connection.id) {
      form.value.connectionId = ''
      form.value.filePath = ''
      form.value.connectionString = ''
    }
    await refreshConnections()
    connectionNotice.value = t('连接配置已删除')
  } catch (e: any) {
    connectionError.value = e?.message || t('删除连接失败')
  }
}

async function onConnectionFileSelected(e: Event) {
  const input = e.target as HTMLInputElement
  const file = input.files?.[0]
  if (!file) return
  connectionUploading.value = true
  connectionError.value = ''
  try {
    const fd = new FormData()
    fd.append('file', file)
    const res = await fetch('/api/uploads', {
      method: 'POST',
      body: fd,
      credentials: 'include',
      headers: { 'Accept-Language': locale.value },
    })
    const text = await res.text()
    let data: any = null
    try { data = text ? JSON.parse(text) : null } catch { data = text }
    if (!res.ok) throw new Error((data && (data.error || data.message)) || t('上传失败: {status}', { status: res.status }))
    connectionForm.value.filePath = data.path
    connectionForm.value.type = 'sqlite'
    if (!connectionForm.value.name?.trim()) connectionForm.value.name = file.name.replace(/\.[^.]+$/, '')
  } catch (e: any) {
    connectionError.value = e?.message || t('上传失败')
  } finally {
    connectionUploading.value = false
    input.value = ''
  }
}

async function doInspect() {
  if (isDb.value) {
    if (!hasConnection.value && isMySql.value && !form.value.connectionString?.trim()) {
      modalError.value = t('请先填写 MySQL 连接字符串')
      return
    }
    if (!hasConnection.value && isPostgres.value && !form.value.connectionString?.trim()) {
      modalError.value = t('请先填写 PostgreSQL 连接字符串')
      return
    }
    if (!hasConnection.value && isSqlite.value && !form.value.filePath?.trim() && !form.value.connectionString?.trim()) {
      modalError.value = t('请先选择 SQLite 数据库文件或填写连接字符串')
      return
    }
    inspecting.value = true
    modalError.value = t('')
    modalInfo.value = ''
    try {
      const info = await apiFetch<any>('/api/datasources/db/inspect', {
        method: 'POST',
        body: JSON.stringify({ definition: baseDefinition(), params: previewParams.value }),
      })
      dbTables.value = info.tables || []
      sourceColumns.value = info.columns || []
      if (!form.value.table && dbTables.value.length) {
        form.value.table = dbTables.value[0]
      }
      if (!sourceColumns.value.length && form.value.table) {
        await loadColumns()
      }
      modalInfo.value = t('连接成功，读取到 {count} 个表。', { count: dbTables.value.length })
    } catch (e: any) {
      modalError.value = e?.message || t('数据库连接失败')
    } finally {
      inspecting.value = false
    }
    return
  }

  if (!form.value.filePath?.trim()) {
    modalError.value = t('请先填写或上传文件路径')
    return
  }
  inspecting.value = true
  modalError.value = t('')
  modalInfo.value = ''
  try {
    const info = await apiFetch<any>('/api/datasources/inspect', {
      method: 'POST',
      body: JSON.stringify({ filePath: form.value.filePath.trim() }),
    })
    sheets.value = info.sheets || []
    if (sheets.value.length && !sheets.value.includes(form.value.sheet)) {
      form.value.sheet = sheets.value[0]
    }
  } catch (e: any) {
    modalError.value = e?.message || t('读取工作表失败')
  } finally {
    inspecting.value = false
  }
}

async function testConnection() {
  if (!isDb.value) return
  if (!hasConnection.value && isMySql.value && !form.value.connectionString?.trim()) {
    modalError.value = t('请先填写 MySQL 连接字符串')
    return
  }
  if (!hasConnection.value && isPostgres.value && !form.value.connectionString?.trim()) {
    modalError.value = t('请先填写 PostgreSQL 连接字符串')
    return
  }
  if (!hasConnection.value && isSqlite.value && !form.value.filePath?.trim() && !form.value.connectionString?.trim()) {
    modalError.value = t('请先选择 SQLite 数据库文件或填写连接字符串')
    return
  }
  testingConnection.value = true
  modalError.value = t('')
  modalInfo.value = ''
  try {
    await apiFetch('/api/datasources/db/test', {
      method: 'POST',
      body: JSON.stringify({ definition: baseDefinition() }),
    })
    modalInfo.value = t('连接测试成功。')
  } catch (e: any) {
    modalError.value = e?.message || t('连接测试失败')
  } finally {
    testingConnection.value = false
  }
}

async function save() {
  modalError.value = t('')
  if (!form.value.name?.trim()) {
    modalError.value = t('请填写名称')
    return
  }
  if (isDerived.value) {
    if (!(form.value.sourceIds || []).length) {
      modalError.value = t('请至少选择一个依赖数据源')
      return
    }
    if (!form.value.customSql?.trim()) {
      modalError.value = t('请填写派生 SQL')
      return
    }
  } else if (isInline.value) {
    if (form.value.inlineUseSql) {
      if (!form.value.customSql?.trim()) {
        modalError.value = t('请填写用于生成表格的 SQL')
        return
      }
    } else {
      const columns = (form.value.inlineColumns || []).filter((c: any) => (c?.name || '').trim())
      if (!columns.length) {
        modalError.value = t('手填表格至少需要一个列名')
        return
      }
      const names = columns.map((c: any) => c.name.trim().toLowerCase())
      if (new Set(names).size !== names.length) {
        modalError.value = t('列名重复')
        return
      }
      for (let i = 0; i < (form.value.inlineRows || []).length; i += 1) {
        if ((form.value.inlineRows[i] || []).length > form.value.inlineColumns.length) {
          modalError.value = t('第 {row} 行的单元格数量多于列数', { row: i + 1 })
          return
        }
      }
    }
  } else if (!isDb.value) {
    if (!form.value.filePath?.trim()) {
      modalError.value = t('请填写文件路径')
      return
    }
    if (!form.value.sheet?.trim()) {
      modalError.value = t('请填写工作表')
      return
    }
  } else {
    if (!hasConnection.value && isMySql.value && !form.value.connectionString?.trim()) {
      modalError.value = t('请填写 MySQL 连接字符串')
      return
    }
    if (!hasConnection.value && isPostgres.value && !form.value.connectionString?.trim()) {
      modalError.value = t('请填写 PostgreSQL 连接字符串')
      return
    }
    if (!hasConnection.value && isSqlite.value && !form.value.filePath?.trim() && !form.value.connectionString?.trim()) {
      modalError.value = t('请选择 SQLite 数据库文件或填写连接字符串')
      return
    }
    if (!form.value.table?.trim() && !form.value.dbSql?.trim()) {
      modalError.value = t('请选择数据库表或填写查询 SQL')
      return
    }
  }
  const computedColumns = (form.value.computedColumns || [])
    .filter((c: any) => (c?.name || '').trim() || (c?.expression || '').trim())
  for (let i = 0; i < computedColumns.length; i += 1) {
    const col = computedColumns[i]
    if (!(col.name || '').trim() || !(col.expression || '').trim()) {
      modalError.value = t('第 {index} 个计算列需要同时填写列名和表达式', { index: i + 1 })
      return
    }
  }
  const computedNames = computedColumns.map((c: any) => (c.name || '').trim().toLowerCase())
  if (new Set(computedNames).size !== computedNames.length) {
    modalError.value = t('计算列名称重复')
    return
  }

  if (!editing.value && !/^[A-Za-z0-9_-]{1,64}$/.test(form.value.id || '')) {
    modalError.value = t('ID 只能包含字母、数字、下划线和短横线')
    return
  }
  saving.value = true
  try {
    const def = fullDefinition()
    const payload: any = {
      ...def,
      id: editing.value ? form.value.id : form.value.id?.trim() || 'ds_' + Math.random().toString(36).slice(2, 8),
      version: editingVersion.value,
      name: form.value.name.trim(),
      project: (form.value.project || '默认项目').trim(),
      headerRowCount: 1,
      range: null,
      dataStartRow: form.value.dataStartRow ? Number(form.value.dataStartRow) : null,
      forwardFillMerged: true,
      skipHiddenRows: true,
      stopAtTotalRow: form.value.stopAtTotalRow !== false,
      totalRowAction: form.value.totalRowAction === 'skip' ? 'skip' : 'stop',
      totalRowKeywords: String(form.value.totalRowKeywordsText || '')
        .split(/[,，;；\n]/)
        .map((item: string) => item.trim())
        .filter((item: string) => item.length > 0),
      typeOverrides: { ...(form.value.typeOverrides || {}) },
      columns: (form.value.columns || []).map((c: any) => ({ name: c.name, type: c.type })),
      description: form.value.description?.trim() || '',
      filters: (form.value.filters || []).map((f: any) => ({
        field: f.field,
        operator: f.operator || '=',
        value: f.value || '',
      })),
    }
    await apiFetch('/api/datasources', { method: 'POST', body: JSON.stringify(payload) })
    modalOpen.value = false
    await load()
  } catch (e: any) {
    modalError.value = e?.message || t('保存失败')
  } finally {
    saving.value = false
  }
}

async function remove(ds: DataSource) {
  if (!auth.canManageDatasources) return
  if (!confirm(t('删除数据源「{name}」？', { name: ds.name }))) return
  try {
    await apiFetch(`/api/datasources/${encodeURIComponent(ds.id)}`, { method: 'DELETE' })
    await load()
  } catch (e: any) {
    alert(e?.message || t('删除失败'))
  }
}

async function exportPreview(format: 'xlsx' | 'csv') {
  if (!previewDefinition.value) {
    alert(t('没有可导出的数据源'))
    return
  }
  exporting.value = true
  try {
    await downloadExport('/api/datasources/export', {
      definition: previewDefinition.value,
      params: { ...previewAppliedParams.value },
      format,
    }, format)
  } catch (e: any) {
    alert(e?.message || t('导出失败'))
  } finally {
    exporting.value = false
  }
}

/// POSTs the export request and saves the response as a file, using the server file name.
async function downloadExport(url: string, payload: any, fallbackName: string) {
  const res = await fetch(url, {
    method: 'POST',
    credentials: 'include',
    headers: { 'Content-Type': 'application/json', 'Accept-Language': locale.value },
    body: JSON.stringify(payload),
  })
  if (!res.ok) {
    let message = t('导出失败: {status}', { status: res.status })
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
  const name = match ? decodeURIComponent(match[1]) : `export.${fallbackName}`

  const blob = await res.blob()
  const href = URL.createObjectURL(blob)
  const link = document.createElement('a')
  link.href = href
  link.download = name
  document.body.appendChild(link)
  link.click()
  link.remove()
  setTimeout(() => URL.revokeObjectURL(href), 1000)
}

async function preview(ds: DataSource) {
  previewTitle.value = ds.name
  previewOpen.value = true
  previewError.value = t('')
  previewData.value = null
  previewAppliedParams.value = {}
  previewDefinition.value = ds
  previewTarget.value = { kind: 'saved', id: ds.id }
  preparePreviewParams(ds.project || '默认项目')
  void resolvePreviewOptions()
  await reloadPreview()
}

function copyTag(ds: DataSource) {
  const tag = `{{#t:${ds.id}}}`
  navigator.clipboard
    ?.writeText(tag)
    .then(() => alert(t('已复制：{tag}', { tag })))
    .catch(() => alert(t('复制失败，请手动复制：{tag}', { tag })))
}

onMounted(load)
</script>
<style scoped>
.inline-grid {
  border-collapse: collapse;
  width: 100%;
}

.inline-grid th,
.inline-grid td {
  border-bottom: 1px solid rgba(var(--rs-neutral-rgb), 0.25);
  padding: 2px 6px;
  text-align: left;
  white-space: nowrap;
  vertical-align: middle;
}

.inline-grid th {
  font-size: 12px;
  font-weight: 600;
  opacity: 0.7;
}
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

.column-type-list {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(230px, 1fr));
  gap: 8px;
  margin-bottom: 8px;
}

.column-type-card {
  min-width: 0;
  border: 1px solid var(--rs-border-light);
  border-radius: 8px;
  background: var(--rs-bg-light);
  padding: 6px 8px;
}

.column-type-name {
  font-size: 12px;
  color: var(--rs-text-primary);
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  margin-bottom: 2px;
}

.column-type-controls {
  display: flex;
  align-items: center;
  gap: 4px;
}

.column-type-select {
  flex: 1 1 auto;
  min-width: 0;
}

.column-type-check {
  flex: 0 0 auto;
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
