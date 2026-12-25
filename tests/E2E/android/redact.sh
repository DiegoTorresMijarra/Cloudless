# Sourced by run.sh, and by the unit test of the suite (unit/redact.spec.ts).

# Installation codes, tokens, link codes and passwords do not leave the job: the repository and its artifacts are public.
# Also in JSON escaped inside a string (\" and \u0022) and in URLs (%3D, %22, %3A).
redact() {
  # What precedes a name: \b does not see the end of «\u0022» nor of «%26».
  local before='(^|[^A-Za-z0-9_]|\\u[0-9A-Fa-f]{4}|%[0-9A-Fa-f]{2})'
  local names='(password|code|link_code|refresh_token|access_token|token|code_verifier)'
  local quote='(\\?"|\\u0022|%22)'
  local separator='( ?([=:]|%3[ADad]) ?)'
  # Until a quote, a separator or a space, in any of the three forms.
  local value='([^]&" ,}\\%[]|%([013-9A-Fa-f][0-9A-Fa-f]|2[013-57-9A-Fa-f])|\\u00([013-9A-Fa-f][0-9A-Fa-f]|2[013-9A-Fa-f]))+'
  sed -E -e 's/(Installation code: ).*/\1***/' -e 's/eyJ[A-Za-z0-9_.-]+/***/g' \
    -e "s/(${before}${names}${quote}?${separator}${quote}?)${value}/\1***/g" \
    -e 's/(Bearer( |%20))[A-Za-z0-9._~+\/=-]+/\1***/g' -e 's#(invitation(\#|%23))[A-Za-z0-9_-]+#\1***#g'
}
