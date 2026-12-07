class Waits {
  WebDriverWait wait = new WebDriverWait(driver, timeout);
  wait.until(d -> revealed.isDisplayed());
}
