# Financial reconciliation

Harness completed the task in one turn, from 10:31:55 to 10:48:19 Moscow time on 2026-12-05. The experiment is **partial**. The baseline fixture passed, and an independent follow-up test reproduced a material violation of the duplicate-ID rule.

## Baseline and independent replay

The supplied prompt embeds 10 synthetic invoice rows and 17 payment rows. Both CSV inputs match those rows. The model delivered all nine requested files. Its CLI exited 0 on the baseline, and its own test suite passed **29/29**. An independent replay calculated totals from the original CSVs using Decimal, verified all four accounting identities, reproduced all eight exception categories, matched both source SHA-256 values and regenerated both output CSVs byte-for-byte. The JSON summary matched after normalizing line endings.

| Metric | RUB | EUR |
| --- | ---: | ---: |
| Active invoice amount | 470,000 | 4,000 |
| Gross receipts | 535,000 | 2,000 |
| Refunds | −15,000 | 0 |
| Net receipts | 520,000 | 2,000 |
| Applied to invoices | 365,000 | 2,000 |
| Receivable | 105,000 | 2,000 |
| Overdue receivable | 45,000 | 500 |
| Overpayment | 10,000 | 0 |
| Unapplied payments | 145,000 | 0 |

Replay from this directory with `python -B verify_finance.py`. The verifier runs in a temporary directory. [Prompt](prompt.md) · [Model program](reconcile.py) · [Model tests](test_reconcile.py) · [Machine-readable verification](verification.json) · [Model report](report.md) · [Model usage notes](model-readme.md).

## Follow-up findings

- For duplicate payment ID `P`, one 50 RUB row and one row with amount `oops` should both be held under the prompt's conflict rule. The model program filters invalid rows before grouping IDs. It posts 50 RUB and records zero conflicts. The replay keeps this failure visible.
- Monetary arithmetic returned exactly 0.3 for 0.1 plus 0.2. An unknown invoice status was treated as active. A refund larger than payment yielded −10 RUB applied and 110 RUB receivable on a 100 RUB invoice. These cases need explicit policy or validation before operational use.
- A later operation with the same ID caused a pre-cutoff payment to be held because conflict grouping precedes cutoff. The specification leaves the precedence between those two rules to be clarified.
- The model report labels an exception section as VAT despite the task containing no VAT calculation. Its attribution of the narrative to the Python CLI is inaccurate. The script emits the two CSV files and summary JSON. The suggested return of an overpayment should be subject to the applicable approval process.
- A colleague scored this run 8.5/10 in a qualitative review. That score is separate from the reproducible pass and fail results.

## Agent trace and timing

Harness recorded **47 steps, 47 tool calls and one compaction**. The final model-authored test run returned 29/29 after resolving a Windows sandbox temporary-directory failure and a subsequent test error. The trace shows that the agent ran an alternate calculation for gross receipts, refunds and net receipts per currency. A separate alternate subtotal check pooled the currencies. Only the independent replay in this archive validates the full table separately by currency.

Basalt's monitor correlated **49 HTTP-200 completions**, including the title and compaction calls. The turn lasted 984.699 s. Median decode rate was 123.6 tok/s and median client TTFT 0.501 s. Median prefill was 2,695.1 tok/s across requests with a positive reported rate, including short cached continuations. For requests with at least 1,024 uncached input tokens, the median was 1,925.2 tok/s. Cumulative traffic included 2,988,904 prompt tokens, 2,796,159 cached tokens and 110,188 generated tokens. These totals aggregate all requests. The maximum prompt in a single request was 93,092 tokens and the longest response contained 27,512 output tokens.

[Structured experiment record](record.json) · [Sanitized API timing](requests.json) · [Agent evidence summary](agent-summary.json).
