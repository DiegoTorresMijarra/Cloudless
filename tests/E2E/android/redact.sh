# Sourced by run.sh, and by the unit test of the suite.
redact() {
  sed -E -e 's/(Installation code: ).*/\1***/' -e 's/eyJ[A-Za-z0-9_.-]+/***/g' \
    -e 's/(("|\b)(password|code|link_code|refresh_token|access_token|token|code_verifier)("?[=:] ?"?))[^&" ,}]+/\1***/g' \
    -e 's/Bearer [A-Za-z0-9._~+\/=-]+/Bearer ***/g' -e 's#(invitation\#)[A-Za-z0-9_-]+#\1***#g'
}
