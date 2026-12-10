# Homograph & Pitch-Accent Test Corpus

Date: 2026-12-10

A standalone Japanese test corpus covering particle-boundary preservation, context-dependent homographs, idioms with special readings, and pitch-accent resolution across 20 lines. Copy the block below into a plain text editor (such as Notepad) to verify OCR + local lookup + LLM disambiguation together.

## Raw Corpus (Copy & Paste)

```text
もうすぐ一時になる。
今日はいい天気だ。
誰が来たの？
彼の為に頑張る。
あっという間に終わった。
もうすぐ一時になるが、一時の気の迷いだ。
一時に大勢の人が集まった。
額に汗をかくが、支払う額は大きい。
ドアが開く。本を開く。
別れは辛い。このカレーは辛い。
人気が高い店だ。人気のない廊下。
海の生物を調べる。夏は生物に気をつける。
絵が下手だ。下手から声をかける。
次の角を曲がる。牛の角を触る。
大家に家賃を払う。音楽の大家に学ぶ。
少し工夫が必要だ。工事現場の工夫が働く。
心中を図る。心中を察する。
表に出ろ。結果をまとめた表。
頭を垂れた。踵を返して去った。
彼は否定して頭を振る。音楽に合わせて頭を振る。
```

## Expected Readings & Reference Notes

| # | Line | Target(s) | Expected Reading(s) | Notes |
| --- | --- | --- | --- | --- |
| 1 | `もうすぐ一時になる。` | `一時` | `いちじ` (`[2]`) | Must not merge `一時` + `に` into `いっとき`/`いちどきに` |
| 2 | `今日はいい天気だ。` | `今日` / `いい天気` | `きょう` (`[1]`) / `いいてんき` (`いい[1]` + `天気[1]`, `[3]`) | Must not merge `は` + `いい`; preserves `いい天気` local pitch |
| 3 | `誰が来たの？` | `誰` | `だれ` (`[1]`) | Preserves particle boundary `誰` + `が` |
| 4 | `彼の為に頑張る。` | `彼` / `為に` | `かれ` (`[1]`) / `ために` (`[2]`) | Preserves particle boundary `彼` + `の` while keeping `為に` |
| 5 | `あっという間に終わった。` | `あっという間に` | `あっというまに` | Idiomatic expression kept intact |
| 6 | `もうすぐ一時になるが、一時の気の迷いだ。` | `一時` (1st) / `一時` (2nd) | `いちじ` (`[2]`) / `いっとき` (`[4,0]`) | Dual occurrences in one sentence with different meanings |
| 7 | `一時に大勢の人が集まった。` | `一時に` | Ambiguous (`いちじ` vs `いちどき`) | Local splits `一時` + `に`; also valid as "at 1 o'clock" without broader context |
| 8 | `額に汗をかくが、支払う額は大きい。` | `額` (1st) / `額` (2nd) | `ひたい` (`[0]`) / `がく` (`[0,2]`) | Issue #2 homograph pair |
| 9 | `ドアが開く。本を開く。` | `開く` (1st) / `開く` (2nd) | `あく` (`[0]`) / `ひらく` (`[2]`) | Intransitive (`あく`) vs transitive (`ひらく`) |
| 10 | `別れは辛い。このカレーは辛い。` | `辛い` (1st) / `辛い` (2nd) | `つらい` (`[0,2]`) / `からい` (`[2]`) | Painful (`つらい`) vs spicy (`からい`) |
| 11 | `人気が高い店だ。人気のない廊下。` | `人気` (1st) / `人気` (2nd) | `にんき` (`[0]`) / `ひとけ` (`[0]`) | Popularity (`にんき`) vs human presence (`ひとけ`) |
| 12 | `海の生物を調べる。夏は生物に気をつける。` | `生物` (1st) / `生物` (2nd) | `せいぶつ` (`[1,0]`) / `なまもの` (`[2]`) | Organism (`せいぶつ`) vs raw/perishable food (`なまもの`) |
| 13 | `絵が下手だ。下手から声をかける。` | `下手` (1st) / `下手` (2nd) | `へた` (`[2]`) / `しもて` (`[0,3]`) or `したて` (`[0]`) | Unskilled (`へた`) vs stage-left/lower position (`しもて`/`したて`) |
| 14 | `次の角を曲がる。牛の角を触る。` | `角` (1st) / `角` (2nd) | `かど` (`[1]`) / `つの` (`[2]`) | Street corner (`かど`) vs horn (`つの`) |
| 15 | `大家に家賃を払う。音楽の大家に学ぶ。` | `大家` (1st) / `大家` (2nd) | `おおや` (`[1]`) / `たいか` (`[1]`) | Landlord (`おおや`) vs grand master (`たいか`) |
| 16 | `少し工夫が必要だ。工事現場の工夫が働く。` | `工夫` (1st) / `工夫` (2nd) | `くふう` (`[0]`) / `こうふ` (`[1]`) | Ingenuity/effort (`くふう`) vs laborer (`こうふ`) |
| 17 | `心中を図る。心中を察する。` | `心中` (1st) / `心中` (2nd) | `しんじゅう` (`[0]`) / `しんちゅう` (`[1,0]`) | Double suicide (`しんじゅう`) vs one's inner thoughts (`しんちゅう`) |
| 18 | `表に出ろ。結果をまとめた表。` | `表` (1st) / `表` (2nd) | `おもて` (`[3]`) / `ひょう` (`[0]`) | Outside/front (`おもて`) vs table/chart (`ひょう`) |
| 19 | `頭を垂れた。踵を返して去った。` | `頭を垂れた` / `踵を返して` | `こうべをたれた` (`頭[0]+垂れた[1]`) / `きびすをかえして` (`踵[0]+返して[1]`) | Inflected idioms (Issue #2) |
| 20 | `彼は否定して頭を振る。音楽に合わせて頭を振る。` | `頭を振る` (1st) / `頭を振る` (2nd) | `かぶりをふる` / `あたまをふる` | Denial idiom (`かぶりをふる`) vs physical head motion (`あたまをふる`); Issue #2 case |
