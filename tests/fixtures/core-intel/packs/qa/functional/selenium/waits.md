# Waiting Strategies (Selenium, functional testing)

An explicit wait polls until a condition holds, made up for this fixture.



```java
  WebDriverWait wait = new WebDriverWait(driver, timeout);
  wait.until(d -> revealed.isDisplayed());
```

---

Source: Selenium, https://www.selenium.dev/documentation/waits (Apache-2.0).
