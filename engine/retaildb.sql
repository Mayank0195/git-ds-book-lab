IF DB_ID('RetailDB') IS NOT NULL DROP DATABASE RetailDB;
GO
CREATE DATABASE RetailDB;
GO
USE RetailDB;
CREATE TABLE dbo.Regions (
    Region_ID      CHAR(3)       NOT NULL PRIMARY KEY,
    Region_Name    VARCHAR(30)   NOT NULL,
    Headquarters   VARCHAR(40)   NOT NULL,
    Manager_Email  VARCHAR(80)   NOT NULL
);
CREATE TABLE dbo.Salespeople (
    Salesperson_ID    CHAR(4)      NOT NULL PRIMARY KEY,
    Salesperson_Name  VARCHAR(60)  NOT NULL,
    Region_ID         CHAR(3)      NOT NULL REFERENCES dbo.Regions (Region_ID),
    Hire_Date         DATE         NOT NULL
);
CREATE TABLE dbo.Customers (
    Customer_ID      CHAR(5)      NOT NULL PRIMARY KEY,
    Customer_Name    VARCHAR(60)  NOT NULL,
    Segment          VARCHAR(20)  NOT NULL,
    City             VARCHAR(40)  NOT NULL,
    Region           VARCHAR(30)  NOT NULL,
    Signup_Date      DATE         NOT NULL,
    Customer_Status  VARCHAR(10)  NOT NULL
);
CREATE TABLE dbo.Products (
    Product_ID    CHAR(4)        NOT NULL PRIMARY KEY,
    Product_Name  VARCHAR(60)    NOT NULL,
    Category      VARCHAR(30)    NOT NULL,
    Subcategory   VARCHAR(30)    NOT NULL,
    Brand         VARCHAR(30)    NOT NULL,
    Unit_Cost     DECIMAL(10, 2) NOT NULL,
    List_Price    DECIMAL(10, 2) NOT NULL
);
CREATE TABLE dbo.Sales (
    Sales_ID        CHAR(7)        NOT NULL PRIMARY KEY,
    Order_Date      DATE           NOT NULL,
    Ship_Date       DATE           NULL,
    Customer_ID     CHAR(5)        NOT NULL REFERENCES dbo.Customers (Customer_ID),
    Product_ID      CHAR(4)        NOT NULL REFERENCES dbo.Products (Product_ID),
    Region_ID       CHAR(3)        NOT NULL REFERENCES dbo.Regions (Region_ID),
    Salesperson_ID  CHAR(4)        NOT NULL REFERENCES dbo.Salespeople (Salesperson_ID),
    Quantity        INT            NOT NULL,
    Unit_Price      DECIMAL(10, 2) NOT NULL,
    Discount        DECIMAL(4, 2)  NOT NULL,
    Cost            DECIMAL(12, 2) NOT NULL,
    Sales_Amount    DECIMAL(12, 2) NOT NULL,
    Profit          DECIMAL(12, 2) NOT NULL
);
CREATE TABLE dbo.Returns (
    Return_ID      CHAR(7)      NOT NULL PRIMARY KEY,
    Sales_ID       CHAR(7)      NOT NULL REFERENCES dbo.Sales (Sales_ID),
    Return_Date    DATE         NOT NULL,
    Return_Reason  VARCHAR(30)  NOT NULL
);
CREATE TABLE dbo.Targets (
    Period            DATE           NOT NULL,
    Region_ID         CHAR(3)        NOT NULL REFERENCES dbo.Regions (Region_ID),
    Product_Category  VARCHAR(30)    NOT NULL,
    Sales_Target      DECIMAL(12, 2) NOT NULL,
    Budget_Amount     DECIMAL(12, 2) NOT NULL,
    PRIMARY KEY (Period, Region_ID, Product_Category)
);
