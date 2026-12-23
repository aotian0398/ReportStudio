<template>
  <div class="rs-page help-page">
    <div class="rs-page-header">
      <div>
        <h1 class="rs-page-title">{{ $t('使用帮助') }}</h1>
        <p class="rs-page-subtitle">{{ $t('从数据源到成品报告：流程、标签写法、快照对比与常见问题。') }}</p>
      </div>
      <div class="rs-page-actions">
        <v-btn variant="outlined" prepend-icon="mdi-play-circle-outline" to="/generate">{{ $t('去生成报告') }}</v-btn>
      </div>
    </div>

    <v-row align="start">
      <v-col cols="12" md="3" class="d-none d-md-block">
        <v-card class="help-toc" variant="outlined">
          <v-card-title class="text-subtitle-1">{{ $t('目录') }}</v-card-title>
          <v-list density="compact" nav>
            <v-list-item
              v-for="item in toc"
              :key="item.id"
              :href="'#' + item.id"
              :title="$t(item.title)"
              density="compact"
            />
          </v-list>
        </v-card>
      </v-col>

      <v-col cols="12" md="9">
        <v-alert type="info" variant="tonal" density="compact" class="mb-4"> {{ $t('本页是完整的使用说明。建议先看「快速开始」，需要写模板标签时直接查「模板标签」一节。') }} </v-alert>

        <!-- 快速开始 -->
        <v-card id="quickstart" class="help-section" variant="outlined">
          <v-card-title>{{ $t('1. 快速开始') }}</v-card-title>
          <v-card-text>
            <p>{{ $t('一份报告的最小流程是五步：') }}</p>
            <ol class="help-list">
              <li><b>{{ $t('数据源') }}</b>{{ $t('：上传 Excel，或连接 MySQL / SQLite，确认表头与列类型。') }}</li>
              <li><b>{{ $t('度量值') }}</b>{{ $t('：定义要统计的数字，例如送检数、合格率、缺陷数合计。') }}</li>
              <li><b>{{ $t('表格') }}</b>{{ $t('（可选）：把筛选、分组、关联后的结果集保存下来，供模板循环使用。') }}</li>
              <li><b>{{ $t('模板') }}</b>{{ $t('：在 Word / HTML / PPTX 里写标签和图表占位，上传后系统会扫描标签。') }}</li>
              <li><b>{{ $t('生成报告') }}</b>{{ $t('：选模板、勾选输出格式、填写参数和报告期，提交后在「概览」下载。') }}</li>
            </ol>
            <p class="help-tip"> {{ $t('默认租户自带一套「设备巡检」样例（数据源、度量值、表格、模板），可以直接点「生成报告」体验完整流程。') }} </p>
            <p class="help-tip"> {{ $t('正式项目建议先建项目、再定义参数（见「项目与参数」一节），这样数据源 SQL 里的') }} <code v-pre>{{p:名称}}</code> {{ $t('才有定义可引用。') }} </p>
          </v-card-text>
        </v-card>

        <!-- 数据源 -->
        <v-card id="datasource" class="help-section" variant="outlined">
          <v-card-title>{{ $t('2. 数据源') }}</v-card-title>
          <v-card-text>
            <h3>{{ $t('Excel 工作簿') }}</h3>
            <ul class="help-list">
              <li>{{ $t('支持') }} <code>.xlsx / .xlsm</code>{{ $t('，单文件上限 64 MB。') }}</li>
              <li>{{ $t('可选工作表、表头行（支持多级表头）、数据区域，能自动跳过隐藏行、遇到「合计」行停止。') }}</li>
              <li>{{ $t('合计行按关键词识别：默认') }} <code>合计 / 总计 / 小计</code>{{ $t('（匹配前 4 个单元格，等于或开头即算）， 可在数据源里填写自定义关键词（如「全公司合计」）；行首合计会自动跳过并继续读数据。') }}</li>
              <li>{{ $t('合计行夹在数据中间时可以选择「停止读取」（默认，合计行之后的数据不要）或「跳过该行继续读取」。') }}</li>
              <li>{{ $t('「类型覆盖」可以把被 Excel 存成文本的编号/日期强制识别为文本或日期。') }}</li>
              <li>{{ $t('保存前可以点「预览」检查列名和前几行数据。') }}</li>
            </ul>

            <h3>{{ $t('多文件合并') }}</h3>
            <p> {{ $t('同一张表被拆成多个文件时，把它们加到「合并文件」里，系统按列名对齐合并；可额外生成「来源文件」列。 所有文件的表头需要一致。') }} </p>
            <p> {{ $t('也可以点「选择文件夹匹配上传」，按「文件名匹配规则」从本地文件夹（含子文件夹）里自动匹配 .xlsx / .xlsm 并上传：支持 * 和 ? 通配符，多个规则用逗号分隔，{name} 代表数据源名称；规则留空时按数据源名称包含匹配。命中文件按相对路径排序，第 1 个作为主文件、其余加入合并文件，替换当前文件列表；忽略 ~$ 临时锁文件，最多 50 个文件。规则随数据源保存，本地目录不会上传到服务端。') }} </p>
            <p> {{ $t('数据源列表页顶部「文件夹批量匹配」可按项目一次匹配全部 Excel 数据源：选择一个项目后，可在弹窗里逐个确认/修改每个 Excel 数据源的规则（留空按名称，支持 * ?、{name}；规则含 / 时按所选文件夹内相对路径匹配，最外层文件夹名可省略），再选择本地文件夹；系统按规则分别匹配并上传（同一文件只上传一次），规则随命中数据源保存，未命中的保持不变，命中已有文件的数据源会先确认替换，完成后在页面顶部列出更新/未匹配/跳过或失败明细。') }} </p>

            <h3>{{ $t('数据库') }}</h3>
            <ul class="help-list">
              <li><b>{{ $t('共享连接配置') }}</b>{{ $t('：在数据源编辑窗口「数据库连接」区域点「管理连接」保存连接配置（名称 / 类型 / 项目 / SQLite 文件或连接字符串），之后多个数据源可从「选择已保存的连接」复用；修改连接会同步引用它的数据源，仍被引用的连接不能删除；留空则按旧方式在内联填写。') }}</li>
              <li>{{ $t('MySQL / MariaDB：填连接字符串，选择表或直接写查询 SQL；建议使用只读账号。') }}</li>
              <li>{{ $t('SQLite：上传') }} <code>.db / .sqlite</code> {{ $t('文件，或使用连接字符串。') }}</li>
              <li>{{ $t('PostgreSQL：填连接字符串（') }}<code>Host=…;Port=5432;Database=…;Username=…;Password=…</code>{{ $t('）， 选择表或写查询 SQL；「读取表」会列出 public schema 下的表与视图。') }}</li>
              <li>{{ $t('可设置读取行数上限，超大表建议先在 SQL 里过滤。') }}</li>
              <li><b>{{ $t('查询 SQL 与下推参数') }}</b>{{ $t('：查询 SQL、行筛选、行级安全条件与预聚合中的') }} <code v-pre>{{p:参数}}</code> {{ $t('都会在下推 SQL 中按参数类型替换；简单指标的聚合下推也会使用项目参数默认值，并校验查询 SQL。') }}</li>
              <li><b>{{ $t('筛选会自动下推') }}</b>{{ $t('：行筛选条件变成数据库的') }} <code>WHERE</code>{{ $t('，只把符合条件的行读回来； 参数会按类型渲染，多选枚举自动变成') }} <code>IN (…)</code>{{ $t('，可选参数留空则整条条件丢弃；单个参数值的') }} <code>LIKE</code> {{ $t('也会下推。') }}</li>
              <li>{{ $t('无法安全翻译的条件（数字列 contains、混合表达式 LIKE、未知列名）不会下推，仍在读取后过滤。') }}</li>
              <li><b>{{ $t('大表表格优化') }}</b>{{ $t('：单数据库来源的结构化表格（无关联 / 表达式 / 快照对比）会直接生成源库的') }} <code>WHERE / GROUP BY / ORDER BY / LIMIT</code>{{ $t('；带表达式、快照对比或多源 JOIN 的表格会先生成 Parquet 列式抽取（ZSTD），再在受控 DuckDB 会话中读取并计算，避免把原始行完整加载进应用内存。数据源的计算列 / 列选择 / 行过滤 SQL 会在抽取视图上重放；单源自定义 SQL 会先物化到本地 DuckDB 表并禁用会话外部文件访问后执行，自定义 SQL 与多源 JOIN 组合或非数据库来源仍自动走原有流程。数据源可配置增量分区列（仅追加，不识别更新删除），首次全量后每次只追加水位以上的新行；抽取缓存可在侧边栏「系统 → 抽取缓存」查看、重建和删除，也可用 /api/extracts 接口管理；租户磁盘配额由 Extracts:MaxBytesPerTenant 控制。') }}</li>
              <li><b>{{ $t('预聚合') }}</b>{{ $t('：勾选分组字段 + 聚合列后，数据库直接') }} <code>GROUP BY</code> {{ $t('返回汇总行， 百万行明细不会全部进内存。开启后下游度量值请用 sum，不要用 count（会变成分组数）。') }}</li>
            </ul>

            <h3>{{ $t('列类型、计算列与显示') }}</h3>
            <ul class="help-list">
              <li>{{ $t('「读取列」读取源文件或数据库的列并保存成数据源快照，之后打开编辑不用重新读取。') }}</li>
              <li>{{ $t('每列可以指定类型：文本 / 数字 / 日期 / 时间 / 时间戳 / 布尔，覆盖自动推断。') }}</li>
              <li>{{ $t('每列右侧的勾选控制「是否显示」；不显示只影响输出，行筛选和计算列仍然可以使用这些列。') }}</li>
              <li>{{ $t('「计算列」按 DuckDB 表达式新增一列（如') }} <code>CAST("登记时间" AS DATE)</code>{{ $t('）； 它在列类型转换') }}<b>{{ $t('之后') }}</b>{{ $t('执行，可以直接使用改好的类型。') }}</li>
            </ul>

            <h3>{{ $t('行筛选与 WHERE 片段') }}</h3>
            <ul class="help-list">
              <li>{{ $t('行筛选是可视化条件（字段 / 操作符 / 值），支持') }} <code>in</code>、<code>contains</code> {{ $t('等。') }}</li>
              <li>{{ $t('「WHERE 片段」写更复杂的条件，例如') }} <code v-pre>"所属站点" IN ({{p:站点}})</code>。</li>
              <li><b>{{ $t('行级安全') }}</b>{{ $t('：按角色限制可见行。规则的角色可选 Owner / Member，或「租户成员 → 角色」里创建的自定义角色（留空=所有人）； 写一段条件，例如') }} <code v-pre>"公司" = '浦东'</code>{{ $t('；多条规则按 AND 组合，读数据库时会一起下推到 SQL。 自定义角色') }}<b>{{ $t('默认拒绝') }}</b>{{ $t('：数据源上没有规则放行该角色时，一行也看不到。规则只由租户所有者维护； API Key / 以所有者或 Member 身份运行的定时任务属于系统身份，不套用按角色的规则。') }}</li>
              <li>{{ $t('日期列按') }}<b>{{ $t('天') }}</b>{{ $t('比较：筛') }} <code>2025-11-18</code> {{ $t('能匹配当天任意时间，也接受') }} <code>2025/11/18</code>。</li>
              <li>{{ $t('勾选「可选参数」的参数留空就是「全部」，相关条件会自动去掉（行筛选、WHERE 片段、度量值/表格筛选都生效）。') }}</li>
              <li>{{ $t('枚举类型默认值是「全部」：下拉选项始终包含「全部」，没选值或选「全部」时该条件不参与过滤。') }}</li>
              <li>{{ $t('预览弹窗里可以给参数临时填值；不填则使用参数默认值。') }}</li>
            </ul>

            <h3>{{ $t('每周/每月换数据') }}</h3>
            <p> {{ $t('不需要新建数据源：进入原数据源 → 编辑 → 重新上传文件 → 保存即可。数据源 ID 不变， 所有度量值、表格继续引用它，无需修改。') }} </p>
            <p class="help-tip"> {{ $t('如果这个数据源配置了「合并文件」，换主文件后记得把旧的合并文件删掉，否则旧数据会被一起合并进来。 另外，如果新文件的列名或工作表名变了，需要同步修改数据源列映射、度量值和表格字段。') }} </p>
          </v-card-text>
        </v-card>

        <!-- 度量值 -->
        <v-card id="metrics" class="help-section" variant="outlined">
          <v-card-title>{{ $t('3. 度量值') }}</v-card-title>
          <v-card-text>
            <h3>{{ $t('聚合方式') }}</h3>
            <ul class="help-list">
              <li><code>count</code> {{ $t('计数、去重计数；') }}<code>sum</code> {{ $t('求和；') }}<code>avg</code> {{ $t('平均。') }}</li>
              <li><code>min</code> / <code>max</code> {{ $t('最值；') }}<code>concat</code> {{ $t('串接；') }}<code>first</code> / <code>last</code> {{ $t('首末条。') }}</li>
              <li>{{ $t('每个度量值可以带筛选条件，例如只统计「检测结论 = 合格」的行。') }}</li>
              <li>{{ $t('度量值可填「单位（可选）」（如 台、项），显示在列表当前值和报告设计器数字卡片右侧；输出格式控制数字格式，单位单独保存。样例数据的「送检总数」等单位来自内置 SampleSeeder。') }}</li>
            </ul>

            <h3>{{ $t('分组与序列') }}</h3>
            <p> {{ $t('设置分组字段后会得到一组序列（如按月、按站点），用于图表；') }}<b>{{ $t('序列度量不能用在正文行内标签里') }}</b>。
            </p>

            <h3>{{ $t('表达式（派生指标）') }}</h3>
            <p>{{ $t('表达式支持的函数：') }}</p>
            <ul class="help-list">
              <li>{{ $t('数学：') }}<code>abs / round / floor / ceil / sqrt / min / max</code></li>
              <li>{{ $t('逻辑：') }}<code>if / ifnull / coalesce / isnull / gt / lt / gte / lte / eq / neq</code></li>
              <li>{{ $t('文本：') }}<code>concat / len / trim / lower / upper / left / right / replace / substring / split_part / strpos / starts_with</code></li>
              <li>{{ $t('日期：') }}<code>today / now / year / month / day / last_day / date_trunc / date_add / date_sub / date_diff</code> {{ $t('（日期写成 ISO 文本，如') }} <code>2026-03-15</code>；<code>date_diff(a, b, "month")</code> {{ $t('按整月计算，b 晚于 a 时为正）') }}</li>
            </ul>
            <pre v-pre class="help-code">{{m_rate}} 可以用表达式定义：
[m_pass] / [m_total]

[m_pass]、[m_total] 引用其它度量值。出现循环引用时系统会直接报错。</pre>

            <h3>{{ $t('参数') }}</h3>
            <p>{{ $t('筛选值、表达式里可以引用生成时填写的参数：') }}</p>
            <pre v-pre class="help-code">检测日期 &gt;= {{p:startDate}}
管理单位 = {{p:org}}</pre>
            <ul class="help-list">
              <li>{{ $t('参数是') }}<b>{{ $t('项目级') }}</b>{{ $t('定义：在「项目管理」卡片或左侧项目树的「参数」节点维护。') }}</li>
              <li>{{ $t('类型：数值 / 文本 / 布尔 / 日期 / 枚举；可设默认值、说明，枚举可选「允许多选」。') }}</li>
              <li>{{ $t('枚举选项可以手填，也可以「来自数据源某列的去重值」，读取时实时取。') }}</li>
              <li>{{ $t('勾选「可选参数」后，留空即「全部」，筛选条件会自动跳过；多选留空同理。') }}</li>
              <li>{{ $t('枚举参数下拉默认包含「全部」，默认值就是「全部」，查询中使用该参数时默认不追加筛选条件。') }}</li>
              <li>{{ $t('日期参数的默认值支持变量与加减：现在、今天、昨天、明天、本周、上周、本月、上月、今年、去年，以及 前x天 / 后x天 / 前x时 / 后x时 / 前x分钟 / 后x分钟；也可写成 今天-7天、现在+2时。按天/周/月/年偏移以今天为基准，按时/分/秒偏移以现在为基准。') }}</li>
              <li>{{ $t('参数页右上角「周期设置」可按项目分别配置日 / 周 / 月周期：日周期切分时刻（如 07:00 表示 07:00 ~ 次日 07:00）、周起始日与切分时刻（如周四 00:00 ~ 下周四 00:00）、月起始日与切分时刻（如 25 号 00:00 ~ 下月 25 号 00:00；当月无该日取月末）。默认均为 00:00、周一、1 号；日期变量的今天/本周/本月及偏移都按该配置计算。') }}</li>
              <li>{{ $t('枚举选项来自数据源时可填「选项过滤条件」（WHERE 片段，支持') }} <code v-pre>{{p:其他参数}}</code>{{ $t('），例如二级分类写') }} <code v-pre>"一级分类" = {{p:一级分类}}</code>{{ $t('，实现一级选好后二级、三级选项逐级收窄。') }}</li>
              <li>{{ $t('保存数据源 / 度量值 / 表格时会校验：') }}<code v-pre>{{p:名称}}</code> {{ $t('必须是当前项目已定义的参数。') }}</li>
            </ul>

            <h3>{{ $t('显示格式') }}</h3>
            <ul class="help-list">
              <li><code>#,##0</code>{{ $t('：带千分位整数；') }}<code>#,##0.00</code>{{ $t('：两位小数。') }}</li>
              <li><code>0.00%</code>{{ $t('：百分比；') }}<code>0.00</code>{{ $t('：普通小数；') }}<code>yyyy-MM-dd</code>{{ $t('：日期。') }}</li>
              <li>{{ $t('格式会同时用于正文标签、表格和图表。') }}</li>
            </ul>
          </v-card-text>
        </v-card>

        <!-- 表格 -->
        <v-card id="tables" class="help-section" variant="outlined">
          <v-card-title>{{ $t('4. 表格') }}</v-card-title>
          <v-card-text>
            <h3>{{ $t('明细表 / 分组汇总表') }}</h3>
            <ul class="help-list">
              <li><b>{{ $t('明细表') }}</b>{{ $t('：选择字段列 + 筛选 + 排序 + 行数上限。') }}</li>
              <li><b>{{ $t('分组汇总表') }}</b>{{ $t('：指定分组字段，其余列用聚合或表达式；分组字段名就是输出列名。') }}</li>
              <li>{{ $t('可关联多个数据源（内/左/右/全连接），关联条件写') }} <code>别名.字段</code>。</li>
            </ul>

            <h3>{{ $t('列类型') }}</h3>
            <ul class="help-list">
              <li><code>field</code>{{ $t('：取数据源字段；') }}<code>agg</code>{{ $t('：聚合；') }}<code>expression</code>{{ $t('：按行引用左侧列计算。') }}</li>
              <li>{{ $t('表达式示例：') }}<code v-pre>[合格数] / [送检数]</code>{{ $t('，格式设为') }} <code>0.00%</code>。</li>
              <li>{{ $t('聚合列可以单独设置列条件，例如只统计合格行。') }}</li>
            </ul>

            <h3>{{ $t('SQL 模式') }}</h3>
            <p> {{ $t('勾选要加载的数据源后，直接写 SQL。勾选列表里会显示数据源 ID， SQL 中用双引号按 ID 引用，例如') }} <code v-pre>SELECT * FROM "ds_devices"</code>。
            </p>

            <h3>{{ $t('列顺序与表达式引用') }}</h3>
            <ul class="help-list">
              <li>{{ $t('列定义每行的 ↑ / ↓ 调整输出顺序，顺序就是预览、报表和报告设计器表格卡的列顺序。') }}</li>
              <li>{{ $t('表达式列可以引用关联来源的字段，写成') }} <code>别名.字段</code>{{ $t('；字段名与列名同名也不会误判循环引用。') }}</li>
              <li>{{ $t('表达式列只能引用它') }}<b>{{ $t('前面') }}</b>{{ $t('的表达式列，需要时把被引用的列上移。') }}</li>
            </ul>

            <h3>{{ $t('汇总行') }}</h3>
            <ul class="help-list">
              <li>{{ $t('汇总行可放在表首或表末，标签列可配置（例如「供电公司」列显示「总计」）。') }}</li>
              <li>{{ $t('数值列自动求和；表达式列按') }}<b>{{ $t('同一表达式') }}</b>{{ $t('用合计值重算，占比/合格率不会变成逐行累加。') }}</li>
            </ul>

            <h3>{{ $t('数字格式') }}</h3>
            <ul class="help-list">
              <li>{{ $t('「数字列默认格式」作用于所有没单独设格式的数字列，SQL 模式也生效。') }}</li>
              <li>{{ $t('列定义里的「格式」只作用于该列，优先级更高。') }}</li>
              <li>{{ $t('默认是') }} <code>#,##0.##</code>{{ $t('（带千分位）；不想要千分位就填') }} <code>0.##</code> {{ $t('或') }} <code>0</code>。</li>
              <li>{{ $t('表格预览显示的就是格式化后的效果。') }}</li>
            </ul>
          </v-card-text>
        </v-card>

        <!-- 模板标签 -->
        <v-card id="templates" class="help-section" variant="outlined">
          <v-card-title>{{ $t('5. 模板标签') }}</v-card-title>
          <v-card-text>
            <p>{{ $t('标签可以写在 Word 正文、表格单元格、页眉页脚中；一段文字被 Word 拆成多个 run 也能识别。') }}</p>

            <h3>{{ $t('行内指标') }}</h3>
            <pre v-pre class="help-code">{{m:m_total}}
{{m:m_rate|0.00%}}</pre>
            <ul class="help-list">
              <li><code>m:</code> {{ $t('后接度量值 ID（也兼容名称）。') }}</li>
              <li><code>|</code> {{ $t('后是本次显示的格式，省略时使用度量值自身格式。') }}</li>
            </ul>

            <h3>{{ $t('条件前缀 / 后缀') }}</h3>
            <pre v-pre class="help-code">{{m:m_change|&gt;0:增加|&lt;0:减少|0.00}}
{{m:m_change|&gt;0:{}↑|&lt;0:{}↓|0}}
{{m:m_total|post:个}}
{{m:m_change|&gt;0:增加|0.00|post: 条}}</pre>
            <ul class="help-list">
              <li>{{ $t('条件片段：') }}<code>&gt;0:增加</code>、<code>&gt;=0:正常</code>、<code>&lt;0:减少</code>、<code>=0:持平</code>、<code>else:其他</code>{{ $t('，按顺序匹配。') }}</li>
              <li>{{ $t('命中条件时数值取绝对值，由文字表达方向：-8 输出「减少8.00」。') }}</li>
              <li>{{ $t('文字里用') }} <code>{}</code> {{ $t('指定数字位置即可做后缀：') }}<code>&gt;0:{}↑</code> → 「12↑」；<code>&gt;0:增加{}个</code> {{ $t('→ 「增加12个」。') }}</li>
              <li><code>pre:共</code> / <code>post:个</code> {{ $t('是固定前后缀，可与格式、条件一起用，例如「共12个」。') }}</li>
              <li><code>prev</code> / <code>yoy</code> / <code>prevDiff</code> / <code>yoyDiff</code> / <code>prevPct</code> / <code>yoyPct</code> {{ $t('同样支持条件片段。') }}</li>
            </ul>

            <h3>{{ $t('条件字体颜色') }}</h3>
            <pre v-pre class="help-code">{{t:tbl_week.缺陷数|color:&gt;100=red,&lt;50=green|#,##0}}
{{t:tbl_week.缺陷数|rank:top3=red,bottom3=green}}
{{m:m_total|color:&gt;=1000=red}}</pre>
            <ul class="help-list">
              <li><code>color:</code> {{ $t('按阈值上色，支持') }} <code>&gt;</code> <code>&gt;=</code> <code>&lt;</code> <code>&lt;=</code> <code>=</code> <code>!=</code>{{ $t('，按顺序匹配。') }}</li>
              <li><code>rank:</code> {{ $t('按整列排名上色：') }}<code>top3</code> {{ $t('前 3 名、') }}<code>bottom3</code> {{ $t('后 3 名，并列共享名次，汇总行不参与。') }}</li>
              <li>{{ $t('两种都写时 rank 优先；只有数字会被着色，文本和空值保持原样。') }}</li>
              <li>{{ $t('颜色可写名称（') }}<code>red</code> / <code>green</code> / <code>blue</code> / <code>orange</code> / <code>gray</code>{{ $t('）或') }} <code>#RRGGBB</code>。</li>
              <li>{{ $t('着色只作用于这一段文字，同一单元格里的其它文字格式不变。') }}</li>
              <li>{{ $t('不想写标签时：表格编辑器每列右侧的调色板按钮可选「前三名标红」「后三名标绿」「大于阈值标红」等预设， 渲染时与标签规则合并生效，冲突时以标签为准；报告设计器的表格卡片也会套用同样的列规则。') }}</li>
            </ul>

            <h3>{{ $t('参数与时间') }}</h3>
            <pre v-pre class="help-code">{{p:reportNo}}
{{p:period}}
{{now}}
{{now|yyyy年M月d日}}</pre>

            <h3>{{ $t('表格循环') }}</h3>
            <p>{{ $t('在表格的一行里放循环标签，同一行其它单元格放字段标签：') }}</p>
            <pre v-pre class="help-code">序号：{{#t:tbl_station}}{{t:tbl_station.__index}}
站点：{{t:tbl_station.所属站点}}
送检数：{{t:tbl_station.送检数}}
合格率：{{t:tbl_station.合格率|0.00%}}</pre>
            <ul class="help-list">
              <li><code v-pre>{{#t:表格ID}}</code> {{ $t('标记模板行，整行按数据行数克隆，模板行本身被移除。') }}</li>
              <li><code v-pre>{{layout.布局ID}}</code> {{ $t('单独的段落会替换为「表格布局」解析后的 Word 表格（含合并表头、分组小计、合计与表尾）。') }}</li>
              <li><code v-pre>{{t:表格ID.字段名}}</code> {{ $t('取当前行字段；') }}<code>__index</code> {{ $t('是 1 开始的行号。') }}</li>
              <li>{{ $t('查找顺序是「表格」优先于「数据源」，ID 和名称都可以用。') }}</li>
              <li>{{ $t('字段格式可用') }} <code>|</code> {{ $t('覆盖：') }}<code v-pre>{{t:tbl_station.送检数|0}}</code>。</li>
            </ul>

            <h3>{{ $t('图表') }}</h3>
            <p> {{ $t('把 Word 图表的系列名称改成') }} <code v-pre>{{m:m_monthly}}</code>{{ $t('，生成时会自动替换分类和数值； 图表类型、颜色、标签等样式保持不变。') }} </p>

            <h3>{{ $t('表格对比列（上一期 / 同比）') }}</h3>
            <p>{{ $t('表格定义里开启「快照对比」后，会按对齐键追加原始值列，后缀可配置：') }}</p>
            <pre v-pre class="help-code">{{t:tbl_station.送检数_上期}}
{{t:tbl_station.送检数_同比}}</pre>
            <p> {{ $t('变化量和变化率不需要新语法，用表达式列即可：') }} <code v-pre>[送检数] - [送检数_上期]</code>、<code v-pre>[送检数] / [送检数_上期] - 1</code>。
            </p>

            <h3>{{ $t('环比 / 同比标签（DOCX）') }}</h3>
            <pre v-pre class="help-code">本期：{{m:m_total}}
上期：{{prev:m_total}}（变化 {{prevDiff:m_total|+0;-0}}，{{prevPct:m_total|+0.0%;-0.0%}}）
去年同期：{{yoy:m_total}}（同比 {{yoyPct:m_total|+0.0%;-0.0%}}）</pre>
            <ul class="help-list">
              <li><code>prev</code> / <code>yoy</code>{{ $t('：上一期 / 去年同期的值。') }}</li>
              <li><code>prevDiff</code> / <code>yoyDiff</code>{{ $t('：差值；') }}<code>prevPct</code> / <code>yoyPct</code>{{ $t('：变化率。') }}</li>
              <li>{{ $t('都支持') }} <code>|格式</code>{{ $t('，也支持') }} <code v-pre>{{prev:m:ID}}</code> {{ $t('写法。') }}</li>
              <li>{{ $t('图表系列名也可用') }} <code v-pre>{{prev:m_x}}</code>、<code v-pre>{{yoy:m_x}}</code>、<code v-pre>{{prevDiff:m_x}}</code>。</li>
              <li>{{ $t('找不到快照时输出为空并给出警告，不会编造数字。') }}</li>
            </ul>

            <h3>{{ $t('HTML / PPTX 模板') }}</h3>
            <ul class="help-list">
              <li>{{ $t('HTML：支持') }} <code v-pre>{{params.x}}</code>、<code v-pre>{{metric.id}}</code>、<code v-pre>{{table.id}}</code>{{ $t('，不支持循环和条件。') }}</li>
              <li>{{ $t('PPTX：文本占位符同 Word；') }}<code v-pre>{{table.id}}</code> {{ $t('形状会替换成真实表格（最多 50 行）；图表系列同样可绑定度量值。') }}</li>
            </ul>
          </v-card-text>
        </v-card>

        <!-- 表格布局 -->
        <v-card id="table-layouts" class="help-section" variant="outlined">
          <v-card-title>{{ $t('5.1 表格布局（多级表头 / 合并单元格）') }}</v-card-title>
          <v-card-text>
            <p>{{ $t('入口：左侧项目树「表格布局」→「新增表格布局」。表格布局只描述展示结构，数据仍来自「表格」，可在多个报告设计器表格卡片和 HTML 模板中复用。') }}</p>
            <ul class="help-list">
              <li><b>{{ $t('生成基础网格') }}</b>{{ $t('：选择项目和数据表格后点击「从表格生成布局」，按输出列自动生成表头行和明细行（字段绑定、数字列右对齐）。') }}</li>
              <li><b>{{ $t('行类型') }}</b>{{ $t('：表头、明细（只能一个模板）、小计（按「分组合计字段」分组并对每组数据汇总）、合计（对全表数据汇总）、表尾；可上移 / 下移 / 删除，表头行可设置跨页重复。') }}</li>
              <li><b>{{ $t('合并单元格') }}</b>{{ $t('：选择单元格后「合并右侧」「合并下方」「拆分」；表头 / 表尾行支持跨行合并。明细行设置「纵向合并字段」后，同一页内连续相同的字段值会自动纵向合并（例如同一库房 / 类别的连续行）。') }}</li>
              <li><b>{{ $t('内容类型') }}</b>{{ $t('：文本、字段（显示明细数据，可覆盖格式）、聚合（sum / count / countDistinct / avg / min / max，字段留空 count 按行数）；可设置对齐、垂直对齐、加粗、斜体、字号、文字颜色、背景色和格式。') }}</li>
              <li><b>{{ $t('分页与合计') }}</b>{{ $t('：表格卡片引用该布局后，仍使用卡片的「起始行 / 最大行数」分页并保留合计行；卡片底部显示当前数据行范围。选择布局后，字号、冻结列、单元格对齐和显示列由布局控制。') }}</li>
              <li><b>{{ $t('交叉表 / 透视布局') }}</b>{{ $t('：打开「交叉表 / 透视布局」开关后配置行字段（可多个）、列字段、一个或多个值字段（聚合 / 显示名称 / 格式）、空值显示、行合计列和列合计行；预览与导出时按数据动态生成多级表头、动态列、数据行与合计行列，手工网格被忽略。') }}</li>
              <li><b>{{ $t('导出与模板') }}</b>{{ $t('：列表页可导出 Excel / Word / HTML；报告设计器的 HTML / PDF / PNG 导出直接渲染布局；HTML 模板与 Word 模板都支持') }} <code v-pre>{{layout.ID}}</code> {{ $t('标签（Word 中该段落会替换为对应的合并表格，建议单独一行放置）。') }}</li>
            </ul>
            <p class="help-tip">{{ $t('布局列表支持按项目筛选、搜索和设计；静态布局最多 50 列、100 行、每行 200 个单元格；透视布局最多 4 个行字段、1 个列字段、8 个值字段。') }}</p>
          </v-card-text>
        </v-card>

        <!-- 环比同比 -->
        <v-card id="compare" class="help-section" variant="outlined">
          <v-card-title>{{ $t('6. 环比与同比') }}</v-card-title>
          <v-card-text>
            <p> {{ $t('每次成功生成报告，系统会按「报告期」保存一份快照（度量值 + 用到的表格）。换了新一期数据后， 仍然可以引用上一期和去年同期的数字。') }} </p>

            <h3>{{ $t('报告期') }}</h3>
            <ul class="help-list">
              <li>{{ $t('生成页可选：日 / 周 / 月 / 季 / 年 / 自定义区间，自动生成') }} <code>2026-W46</code>、<code>2026-11</code> {{ $t('这类标签。') }}</li>
              <li>{{ $t('也可以用参数') }} <code>period</code> {{ $t('指定，支持') }} <code>2026-W46</code>、<code>2026-11</code>、<code>2026Q4</code>、<code>2026-11-18~2026-11-24</code> {{ $t('等写法。') }}</li>
            </ul>

            <h3>{{ $t('自动匹配规则') }}</h3>
            <ul class="help-list">
              <li><b>{{ $t('环比') }}</b>{{ $t('：同模板下，结束日期不晚于本期开始、且开始日期最晚的一份快照。') }}</li>
              <li><b>{{ $t('同比') }}</b>{{ $t('：开始日期最接近「本期开始 − 1 年」、粒度一致、差值不超过一个周期长度。') }}</li>
              <li>{{ $t('同一期重跑不会拿自己做对比。') }}</li>
              <li>{{ $t('也可以在下拉框里手动指定对比快照；任务结果会回显实际对比的期次。') }}</li>
            </ul>

            <v-alert type="warning" variant="tonal" density="compact" class="my-3"> {{ $t('顺序很重要：') }}<b>{{ $t('先生成本期报告（自动保存快照），再替换数据源文件') }}</b>{{ $t('。 如果先换文件，本期数字就无法再算出来。') }} </v-alert>

            <p> {{ $t('启用功能之前的历史期没有快照，所以第一年的同比会为空。如果保留了旧 Excel， 可以按历史期把数据源指向旧文件各生成一次来补齐。') }} </p>
          </v-card-text>
        </v-card>

        <!-- 生成与下载 -->
        <v-card id="generate" class="help-section" variant="outlined">
          <v-card-title>{{ $t('7. 生成与下载') }}</v-card-title>
          <v-card-text>
            <ul class="help-list">
              <li>{{ $t('选择模板和输出格式（可多选）：DOCX / PDF / HTML / PPTX。') }}</li>
              <li>{{ $t('填写参数 JSON，例如') }} <code v-pre>{"reportNo":"R-2026-46","org":"浦东"}</code>。</li>
              <li>{{ $t('选择报告期和对比快照（可选），提交后任务在后台渲染。') }}</li>
              <li>{{ $t('任务完成会显示警告（例如缺少参数、标签未找到、快照缺失），请先看警告再下载。') }}</li>
              <li>{{ $t('下载链接带签名和有效期，默认 60 分钟；过期后回「概览」重新获取。') }}</li>
              <li>{{ $t('生成的报告默认保留 30 天，上传文件保留 7 天，可在配置里调整。') }}</li>
            </ul>

            <h3>{{ $t('PDF 说明') }}</h3>
            <p> {{ $t('PDF 需要服务器上有 Microsoft Word（Windows）或 LibreOffice（Linux）， 优先用 Word，失败时自动尝试 LibreOffice。两者都没有时请改为生成 DOCX。') }} </p>

            <h3>{{ $t('格式对应关系') }}</h3>
            <ul class="help-list">
              <li>{{ $t('Word 模板：输出 DOCX / PDF；如果同时勾 HTML，会得到一个参数与警告的摘要页。') }}</li>
              <li>{{ $t('HTML 模板：只能输出 HTML。') }}</li>
              <li>{{ $t('PPTX 模板：只能输出 PPTX。') }}</li>
            </ul>
          </v-card-text>
        </v-card>

        <!-- 项目与参数 -->
        <v-card id="parameters" class="help-section" variant="outlined">
          <v-card-title>{{ $t('8. 项目与参数') }}</v-card-title>
          <v-card-text>
            <p> {{ $t('项目是内容的分类方式：数据源、度量值、表格、模板、报告设计器和参数都归属于某个项目。 左侧「项目管理」树按项目列出各类数量，点击可以只看该项目的列表。') }} </p>
            <ul class="help-list">
              <li>{{ $t('新建内容（数据源 / 度量值 / 表格 / 报告设计器 / 模板）时，「所属项目」是下拉选择，默认就是当前正在查看的项目； 上传模板时顶部也有「上传到项目」可选。') }}</li>
              <li>{{ $t('项目改名会自动带走内部所有定义。') }}</li>
              <li>{{ $t('删除非空项目会把内容移动到「默认项目」，不会丢数据。') }}</li>
              <li><b>{{ $t('参数是项目级定义') }}</b>{{ $t('：在项目卡片右下角的「参数」按钮，或左侧项目树的「参数」节点维护。') }}</li>
              <li>{{ $t('参数有类型（数值 / 文本 / 布尔 / 日期 / 枚举）、默认值、说明；枚举可允许多选、选项可来自数据源某列的去重值。') }}</li>
              <li>{{ $t('数据源、度量值、表格里写') }} <code v-pre>{{p:名称}}</code> {{ $t('引用参数；保存时会校验参数是否在当前项目定义过。') }}</li>
              <li>{{ $t('同一个参数名在不同项目里互不影响；跨项目引用会报「参数未定义」。') }}</li>
            </ul>
            <h3>{{ $t('文件夹（分组）') }}</h3>
            <ul class="help-list">
              <li>{{ $t('内容多了可以在项目内部再分一层文件夹：任一列表行点「移动到文件夹」，选已有或输入新名称；留空是「未分类」。') }}</li>
              <li>{{ $t('左侧项目树会在该类型下显示文件夹，点一下就只看这个文件夹里的内容（地址栏带') }} <code>?folder=</code>{{ $t('，可以收藏/分享）。') }}</li>
              <li>{{ $t('文件夹按「类型 + 项目」隔离：度量值的「核心指标」和表格的「核心指标」互不相干。') }}</li>
              <li>{{ $t('把文件夹改名到已存在的名字等于合并；删除项目时文件夹会随内容迁移到默认项目。') }}</li>
            </ul>

            <p class="help-tip"> {{ $t('建议顺序：先建项目 → 定义参数 → 配数据源（可用参数做筛选）→ 建度量值/表格 → 做报告设计器或模板。') }} </p>
          </v-card-text>
        </v-card>

        <!-- 看板 -->
        <v-card id="dashboards" class="help-section" variant="outlined">
          <v-card-title>{{ $t('9. 报告设计器') }}</v-card-title>
          <v-card-text>
            <p>{{ $t('入口：顶部导航「报告设计器」→ 新建报告，或打开已有报告继续设计。') }}</p>

            <h3>{{ $t('画布与卡片') }}</h3>
            <ul class="help-list">
              <li>{{ $t('一份报告可以有多张画布，用顶部标签切换；点「＋」新增画布。') }}</li>
              <li>{{ $t('画布尺寸在右侧「画布设置」里修改，整份报告共用一套尺寸；可选 A4 / A3 / B5 / B4 / A5 / Letter 等常用纸张预设，支持标尺和辅助线，可设置背景色和起始画布。') }}</li>
              <li>{{ $t('纸张预设按 96 DPI 换算成像素，含 A4 / A3 / B5 / B4 / A5 / Letter / Legal 的纵向与横向；也可以直接输入画布宽高。') }}</li>
              <li>{{ $t('编辑时画布上方和左侧显示标尺；可以从标尺拖入画布创建辅助线，也可以在右侧添加、精确修改或删除辅助线。拖动卡片或调整尺寸时会吸附到辅助线，预览和导出不显示标尺与辅助线。') }}</li>
              <li>{{ $t('右侧设置面板右上角的「?」按钮会打开统一的填写说明，包含画布设置和各类卡片的字段说明；设置面板内不再显示零散提示。') }}</li>
              <li>{{ $t('画布单位可选 px 或毫米（mm）：宽高、标尺刻度、卡片坐标和辅助线坐标都会按当前单位显示和输入，内部仍按 96 DPI 换算为像素保存。') }}</li>
              <li>{{ $t('表格卡片可以分别设置标题对齐和单元格对齐（左 / 中 / 右），并可勾选要显示的列；隐藏的列不会显示，也不参与横向滚动与冻结列偏移。') }}</li>
              <li>{{ $t('表格的排序只作用于数据行，汇总行按「位置」固定在表首或表尾；预览和表格卡片限制显示行数时也不会截掉汇总行，并保持加粗。') }}</li>
              <li>{{ $t('SQL 查询自己生成的合计行（前 4 列中出现「合计」「总计」「小计」等标签）也会自动识别，固定到表格尾行并加粗；排序、分页、刷新图表或切换筛选后位置保持不变。') }}</li>
              <li>{{ $t('折线图和面积图可勾选「拟合成曲线（平滑折线）」；多系列柱状图 / 折线图等除了主色外，还能为后续每个系列单独设置颜色。') }}</li>
              <li>{{ $t('图表卡片可以设置标题对齐；多系列图和饼图 / 环形图还可以选择图例位置（自动 / 顶部 / 右侧 / 底部 / 左侧）和调节图例距边框的距离（0–2000 px）。距离支持缩写写法：l/t/r/b 分别表示左/上/右/下，例如 l20,t10,r20,b15，也可以用 - 或空格分隔多条（l20-t10）；未写的边沿用默认距离。') }}</li>
              <li>{{ $t('左侧添加卡片：数字 / 图表 / 表格 / 文本 / 图像。') }}</li>
              <li>{{ $t('拖动卡片移动，拖动四角缩放；右侧面板可以精确输入位置、尺寸、圆角、阴影等。') }}</li>
            </ul>

            <h3>{{ $t('卡片类型') }}</h3>
            <ul class="help-list">
              <li><b>{{ $t('数字卡片') }}</b>{{ $t('：绑定标量度量值，可设置格式、前后缀、数值字号和颜色。') }}</li>
              <li><b>{{ $t('图表卡片') }}</b>{{ $t('：数据来源可以选「度量值」（分组序列）或「表格」（分类列 + 数值列）； 支持柱状图、横向柱状图、折线图、面积图、饼图、环形图、散点图、气泡图、 瀑布图（逐项增减累计）、漏斗图（转化/占比）、仪表盘（取第一个值，量程自动取整）、 矩形树图（面积占比）、热力图（需要表格的分类 / 行 / 值三列，颜色深浅表示大小）。') }}</li>
              <li><b>{{ $t('多系列') }}</b>{{ $t('：柱状图、横向柱状图、折线图、面积图可多选多个分组序列度量值，或从表格中多选多个数值列（共用分类列），绘制多个系列并自动显示图例；多度量值分类取并集，缺少的分类补 0，最多 12 个系列。') }}</li>
              <li><b>{{ $t('X 轴标签') }}</b>{{ $t('：柱状图、折线图、面积图、瀑布图、热力图的卡片属性可设置「X 轴跳过标签数（0=全部）」。默认 0 显示全部标签；数据过多时设为 N，表示每显示 1 个标签后跳过 N 个再显示，只影响标签显示、不减少数据与柱子。') }}</li>
              <li><b>{{ $t('表格卡片') }}</b>{{ $t('：绑定表格，设置起始行、最大行数和字号；表格定义里可给每列设列宽，卡片属性可设「冻结前几列」， 宽表横向滚动时前 N 列保持可见。选择「表格布局」后按布局渲染复杂表头、合并单元格、分组小计与表尾。') }}</li>
              <li><b>{{ $t('参数输入卡片') }}</b>{{ $t('：绑定项目参数，按参数类型显示数值框 / 文本框 / 开关 / 日期 / 下拉（枚举可多选）， 改值只刷新依赖该参数的卡片。') }}</li>
              <li><b>{{ $t('文本卡片') }}</b>{{ $t('：静态文本，支持字号、颜色、加粗、斜体、对齐。') }}</li>
              <li><b>{{ $t('图像卡片') }}</b>{{ $t('：上传 PNG / JPG / GIF / WEBP（≤ 12 MB），可选裁剪填满或完整显示。') }}</li>
            </ul>

            <h3>{{ $t('画布跳转') }}</h3>
            <p> {{ $t('在卡片属性的「点击跳转到画布」里选择目标画布。预览和导出的 HTML 中，点击该卡片就会切换到目标画布。') }} </p>

            <h3>{{ $t('刷新与缓存') }}</h3>
            <ul class="help-list">
              <li>{{ $t('修改卡片属性只重算当前卡片；修改参数只重算引用该参数的卡片，其余卡片保留原数据。') }}</li>
              <li>{{ $t('同一份报告的结果会在服务端缓存') }} <b>{{ $t('10 秒') }}</b>{{ $t('，多人同时打开或重复刷新会直接复用。') }}</li>
              <li>{{ $t('打开报告、切换画布、进入预览都会强制刷新，不必担心看到旧数据。') }}</li>
              <li><b>{{ $t('图表联动') }}</b>{{ $t('：点击柱子 / 扇区 / 漏斗层 / 热力格子，会把该分类作为筛选应用到其它卡片 （被点的卡片不变；明细表的汇总行会被去掉）；再点一次或点顶部标签的 × 取消。') }}</li>
              <li>{{ $t('数字卡片默认不参与联动；在卡片属性里选「响应联动字段」后，点击该列的分类会让这张卡只统计该分类。') }}</li>
              <li>{{ $t('按住 Ctrl / ⌘ 点击可以多选（取并集）；切换画布筛选仍然有效，来源卡片不在当前画布时会标注「来自其它画布」。') }}</li>
            </ul>

            <h3>{{ $t('预览与导出') }}</h3>
            <ul class="help-list">
              <li>{{ $t('右上角「预览」会隐藏编辑面板，按实际效果浏览并测试画布跳转。') }}</li>
              <li>{{ $t('预览时工具栏可以收起（右上角 ⌃），鼠标移到窗口顶部边缘或按 Esc 重新显示。') }}</li>
              <li><b>{{ $t('当前画布 · HTML') }}</b>{{ $t('：单页离线文件，图片内嵌为 base64，可直接发给别人打开。') }}</li>
              <li><b>{{ $t('全部画布 · HTML') }}</b>{{ $t('：带画布导航的多页文件。') }}</li>
              <li><b>{{ $t('当前画布 · PDF') }}</b>{{ $t('：需要服务器安装 Chromium / Edge / Chrome（可配置') }} <code>Pdf:ChromiumPath</code>{{ $t('），按画布像素尺寸输出单页 PDF。') }}</li>
              <li><b>{{ $t('当前画布 · 图片（PNG）') }}</b>{{ $t('：2 倍分辨率截图，适合贴进汇报材料（需要服务器有 Chromium / Edge）。') }}</li>
              <li>{{ $t('导出前会自动保存；有未保存修改时离开编辑器会提示确认。') }}</li>
            </ul>

            <p class="help-tip"> {{ $t('数字卡片只能绑定标量度量值；图表卡片需要带分组字段的序列度量值。绑定不匹配时卡片会直接显示原因。') }} </p>
          </v-card-text>
        </v-card>

        <!-- 定时任务 -->
        <v-card id="schedules" class="help-section" variant="outlined">
          <v-card-title>{{ $t('10. 定时任务与推送') }}</v-card-title>
          <v-card-text>
            <p>{{ $t('入口：左侧「定时任务」。按天 / 周 / 月自动生成报告，并推送给收件人。') }}</p>
            <ul class="help-list">
              <li>{{ $t('频率：每天 / 每周（选星期）/ 每月（选几号），执行时间写') }} <code>HH:mm</code>{{ $t('，使用服务器本地时间。') }}</li>
              <li>{{ $t('报告期：可自动取当天 / 前一天 / 本周 / 上一周 / 本月 / 上个月，写入渲染任务的') }} <code>period</code> {{ $t('参数。') }}</li>
              <li>{{ $t('输出格式可多选；服务器没有 PDF 转换器时会自动跳过 PDF，只生成其它格式。') }}</li>
              <li>{{ $t('邮件收件人用逗号或换行分隔，附件是生成的报告文件（单封邮件附件合计上限 20 MB）。') }}</li>
              <li>{{ $t('企业微信：填群机器人 Webhook（') }}<code>https://qyapi.weixin.qq.com/...</code>{{ $t('），发送 Markdown 摘要。') }}</li>
              <li>{{ $t('关闭「启用」后不再自动触发，仍可点「立即运行」手动生成一次。') }}</li>
            </ul>
            <p class="help-tip"> {{ $t('邮件服务器在') }} <code>appsettings.json</code> {{ $t('的') }} <code>Notify:Smtp</code> {{ $t('配置；未配置时任务照常生成报告但不发送邮件。 多实例部署时只在一台实例开启调度器（其余设') }} <code>Schedules:WorkerEnabled=false</code>{{ $t('），避免重复生成。') }} </p>
          </v-card-text>
        </v-card>

        <!-- 告警 -->
        <v-card id="alerts" class="help-section" variant="outlined">
          <v-card-title>{{ $t('11. 指标告警') }}</v-card-title>
          <v-card-text>
            <p>{{ $t('入口：左侧「告警」。按天 / 周 / 月检查一个标量指标是否越过阈值，异常时通知。') }}</p>
            <ul class="help-list">
              <li>{{ $t('条件支持') }} <code>&gt;</code> <code>&gt;=</code> <code>&lt;</code> <code>&lt;=</code> <code>=</code> <code>!=</code>{{ $t('； 序列度量（带分组字段）不能用于告警。') }}</li>
              <li>{{ $t('频率与报告期和定时任务一致，报告期会写入') }} <code>period</code> {{ $t('参数。') }}</li>
              <li>{{ $t('默认「仅在状态变化时通知」：正常→告警发一次、告警→恢复发一次；关闭后每次触发都通知。') }}</li>
              <li>{{ $t('列表显示上次结果（告警 / 正常 / 失败）和当前值，可随时「立即检测」。') }}</li>
              <li>{{ $t('「消息对比」选环比 / 同比后，通知里会带上上期或去年同期的值与变化率 （取渲染快照，需要先设置报告期；找不到快照时提示“较上期无数据”）。') }}</li>
              <li>{{ $t('通知走邮件和企业微信群机器人；未配置邮件时仍会评估并记录状态。') }}</li>
            </ul>
          </v-card-text>
        </v-card>

        <!-- 租户与成员 -->
        <v-card id="tenants" class="help-section" variant="outlined">
          <v-card-title>{{ $t('12. 租户与成员') }}</v-card-title>
          <v-card-text>
            <p>{{ $t('每个客户是一个独立租户，数据源、度量值、表格、模板、报告设计器、任务和快照都互相隔离。') }}</p>

            <h3>{{ $t('自助注册') }}</h3>
            <ul class="help-list">
              <li>{{ $t('第一个注册账号是平台管理员，加入默认示例租户。') }}</li>
              <li>{{ $t('之后每个新注册账号会自动创建一个独立租户，注册者成为该租户的') }}<b>{{ $t('所有者') }}</b>{{ $t('，默认不带样例数据。') }}</li>
              <li>{{ $t('平台管理员可以在后台新建租户，或通过配置') }} <code>Tenancy:SeedNewTenants</code> {{ $t('让新租户自带样例。') }}</li>
            </ul>

            <h3>{{ $t('成员邀请') }}</h3>
            <ul class="help-list">
              <li>{{ $t('所有者进入「系统 → 租户成员」，输入对方') }}<b>{{ $t('已注册的邮箱') }}</b>{{ $t('即可加入。') }}</li>
              <li>{{ $t('被邀请人登录后，在顶部租户菜单切换到该租户即可访问数据。') }}</li>
              <li>{{ $t('所有者可以创建、删除角色，修改成员角色或移除成员；至少保留一个所有者。') }}</li>
            </ul>

            <h3>{{ $t('角色与切换') }}</h3>
            <ul class="help-list">
              <li><b>{{ $t('所有者') }}</b>{{ $t('：管理成员与角色、重命名租户，并拥有全部数据权限。') }}</li>
              <li><b>{{ $t('成员') }}</b>{{ $t('：查看和编辑该租户的全部数据，不能管理成员与角色；行级安全规则若选中 Member，也会限制成员可见的行。') }}</li>
              <li><b>{{ $t('自定义角色') }}</b>{{ $t('：由所有者在「租户成员 → 角色」创建并分配，') }}<b>{{ $t('只用于行级安全（RLS）过滤数据行') }}</b>{{ $t('，不改变功能权限。 看不到没有规则放行的数据源；生成报告、定时任务和告警也按创建者的角色过滤。') }}</li>
              <li>{{ $t('一个账号可以属于多个租户，顶部显示当前租户；点击可切换，切换后页面会重新加载。') }}</li>
            </ul>

            <p class="help-tip"> {{ $t('同一租户内的成员共享数据；如果两个人需要完全隔离的数据，应分别创建/使用不同租户。') }} </p>
          </v-card-text>
        </v-card>

        <!-- FAQ -->
        <v-card id="faq" class="help-section" variant="outlined">
          <v-card-title>{{ $t('13. 常见问题') }}</v-card-title>
          <v-card-text>
            <h3>{{ $t('新账号为什么会看到设备巡检样例？') }}</h3>
            <p> {{ $t('只有') }}<b>{{ $t('平台初始化时创建的默认租户') }}</b>{{ $t('带设备巡检样例。自助注册的每个新账号会创建自己的独立租户， 默认是空的；平台管理员可以通过') }} <code>Tenancy:SeedNewTenants</code> {{ $t('让新租户也带样例。') }} </p>

            <h3>{{ $t('换了数据源文件，为什么数字没变？') }}</h3>
            <p> {{ $t('确认保存的是原来的数据源（ID 未变），并检查文件修改时间；系统按文件修改时间缓存。 如果配置了合并文件，旧文件可能还在参与合并。') }} </p>

            <h3>{{ $t('同比/环比为空？') }}</h3>
            <ul class="help-list">
              <li>{{ $t('这一期之前没有快照（功能启用得晚，或历史期没生成过）。') }}</li>
              <li>{{ $t('报告期没填或无法解析，快照无法按日期匹配。') }}</li>
              <li>{{ $t('任务警告里会说明「未找到上一期/去年同期快照」。') }}</li>
            </ul>

            <h3>{{ $t('PDF 生成失败？') }}</h3>
            <p>{{ $t('Linux 上安装 LibreOffice（') }}<code>libreoffice-writer</code>{{ $t('）；Windows 上安装 Word。也可以先只生成 DOCX。') }}</p>

            <h3>{{ $t('上传的 Excel 超过 64 MB？') }}</h3>
            <p>{{ $t('先在 Excel 里拆分或删除无用列/行；服务端上限由部署配置决定。') }}</p>

            <h3>{{ $t('改了参数，报告设计器为什么只刷新几张卡片？') }}</h3>
            <p> {{ $t('系统会分析每张卡片依赖哪些参数，参数变化时只重算相关卡片，其它卡片保留原数据（顶部只出现一条细进度条）。 打开报告、切换画布、进入预览都会强制整板刷新。') }} </p>

            <h3>{{ $t('数据源预览提示「模板参数未提供」？') }}</h3>
            <p> {{ $t('说明 SQL 或筛选里用了') }} <code v-pre>{{p:名称}}</code>{{ $t('，但没有给值也没有默认值。给参数设一个默认值， 或在预览弹窗里填值即可；勾选「可选参数」的参数留空会当作「全部」，枚举参数未填默认值时默认就是「全部」。') }} </p>

            <h3>{{ $t('为什么某个参数在另一个项目里用不了？') }}</h3>
            <p> {{ $t('参数是项目级定义。请在目标项目里新增同名参数，或到参数页把该参数改到目标项目（注意改项目后原项目里引用它的 SQL 会报未定义）。') }} </p>

            <h3>{{ $t('账号与权限') }}</h3>
            <ul class="help-list">
              <li>{{ $t('第一个注册的账号是平台管理员，可以管理租户与用户（禁用/启用、重置密码）。') }}</li>
              <li>{{ $t('每个账号注册时自动拥有自己的租户，并成为所有者；可以通过「租户成员」邀请其它已注册账号。') }}</li>
              <li>{{ $t('同一租户的成员共享数据；不同租户之间完全隔离。账号可在顶部切换已加入的租户。') }}</li>
            </ul>
          </v-card-text>
        </v-card>

        <!-- 联系 -->
        <v-card id="contact" class="help-section" variant="outlined">
          <v-card-title>{{ $t('14. 联系支持') }}</v-card-title>
          <v-card-text>
            <p>{{ $t('遇到问题请联系平台管理员：') }}</p>
            <p class="help-contact"> {{ $t('微信：') }}<b>aotian0398</b><br />
              QQ：<b>284207417</b>
            </p>
            <p class="help-tip"> {{ $t('反馈时请附上：任务 ID、模板名称、页面上的错误提示或任务警告文本，便于快速定位。') }} </p>
          </v-card-text>
        </v-card>
      </v-col>
    </v-row>
  </div>
</template>

<script setup lang="ts">
const toc = [
  { id: 'quickstart', title: '快速开始' },
  { id: 'datasource', title: '数据源' },
  { id: 'metrics', title: '度量值' },
  { id: 'tables', title: '表格' },
  { id: 'table-layouts', title: '表格布局' },
  { id: 'templates', title: '模板标签' },
  { id: 'compare', title: '环比与同比' },
  { id: 'generate', title: '生成与下载' },
  { id: 'parameters', title: '项目与参数' },
  { id: 'dashboards', title: '报告设计器' },
  { id: 'schedules', title: '定时任务与推送' },
  { id: 'alerts', title: '指标告警' },
  { id: 'tenants', title: '租户与成员' },
  { id: 'faq', title: '常见问题' },
  { id: 'contact', title: '联系支持' },
]
</script>

<style scoped>
.help-page {
  scroll-behavior: smooth;
}

.help-toc {
  position: sticky;
  top: 84px;
}

.help-section {
  margin-bottom: 16px;
  scroll-margin-top: 84px;
}

.help-section :deep(.v-card-title) {
  font-size: 1.05rem;
  font-weight: 600;
}

.help-section :deep(h3) {
  font-size: 0.95rem;
  font-weight: 600;
  margin: 18px 0 8px;
}

.help-section :deep(h3:first-child) {
  margin-top: 0;
}

.help-list {
  padding-left: 20px;
  line-height: 1.9;
}

.help-list li {
  margin-bottom: 4px;
}

.help-code {
  margin: 8px 0 12px;
  padding: 12px 14px;
  border-radius: 8px;
  overflow: auto;
  font-family: var(--rs-font-help);
  font-size: 13px;
  line-height: 1.6;
  background: rgba(var(--v-theme-on-surface), 0.06);
}

.help-tip {
  margin-top: 10px;
  padding: 10px 12px;
  border: 1px solid rgba(var(--v-theme-primary), 0.35);
  border-radius: 4px;
  background: rgba(var(--v-theme-primary), 0.08);
  color: rgba(var(--v-theme-on-surface), 0.82);
  font-size: 0.875rem;
}

.help-contact {
  font-size: 1rem;
  line-height: 1.9;
}

code {
  font-family: var(--rs-font-help);
  font-size: 0.86em;
  padding: 1px 5px;
  border-radius: 4px;
  background: rgba(var(--v-theme-on-surface), 0.08);
}
</style>
