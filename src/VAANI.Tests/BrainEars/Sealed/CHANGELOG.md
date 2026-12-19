# Sealed set changelog

## ears_sealed_v1 - 2026-12-12 (decontamination re-authoring, BEFORE any real-model measurement)
The decontamination test (`Eval.DecontaminationTests`) found 4 sealed sentences that also appear in product source
(`Reflex/ClockReflex.cs`, `Ears/PromptEars.cs` few-shot examples, `Ears/RepliesEars.cs`). Two were prompt examples, i.e. real
contamination (the model would see the answer). The sealed items were re-worded; labels, situations and traps are unchanged.
Product prompt/reflex text was NOT changed to fit the set. No real-model run had used this set yet.

| id | old wording | new wording |
|---|---|---|
| en-011 | Stop talking | Enough talking for now, please |
| hi-011 | बोलना बंद करो | अब चुप हो जाओ, बहुत बोल लिया |
| hi-061 | आज कौन सी तारीख है | ज़रा बताओ, आज महीने की कौन सी तारीख़ है |
| hi-066 | कैसी हो | और बताओ, तुम आज कैसी हो |

sha256 before: 1b1c50cc78890ecced0e02f715e1ff503fdc0e403c2774ae9ddc5bce7d6bca46
sha256 after:  bfa2a03f29ad48a6591392e48bae15f8ff7c8fe0311d8242d2e55961b1c87b84
